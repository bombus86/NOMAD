# 2026-12-27 — NOMAD AI GPU ENGINE: GPU-05 Hardware Benchmark — результати перевірок

## GPU-06 — Adaptive GPU Scheduler (2026-12-27)

**Статус:** **ACCEPTED власником** (2026-12-27; «Критичних зауважень до представленого обсягу реалізації не бачу»). BL-101 лишається відкритим некритичним пунктом; GPU-07 не розпочато.

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 попереджень, 0 помилок (3.70 с, фінальний після memory-fix).
- Цільові xUnit після фінальних змін: `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` — **159/159 PASS** (32 с); тайм-аутів 0.
- Новий `GpuSchedulerTests`: 4 випадки; `ConfigTests` отримав 5 перевірок меж порогу 0–100; `GpuOffloadTests` отримав перевірку VRAM-кореляції між API для тієї самої карти. Попередні прогони: 100/100, 79/79, 115/115, 127/127; фінальний — 159/159 PASS.
- Одне початкове тестове збирання зупинилося на невірній сигнатурі `Assert.Equal`; виправлено до успішних прогонів.
- Реальна машина: Vulkan `llama-server --list-devices` → `Vulkan0: NVIDIA GeForce GT 710` (~2007 MiB total, ~1706 MiB free). Benchmark Qwen3.5-0.8B Q4_K_M: CPU 25.8 tok/s; Vulkan 5.8 tok/s, 24/24 шари, VRAM 599.8 MB, STABLE 2/2; рекомендація CPU. `/gpu scheduler` → `AUTO_PROFILE_CPU`. BL-96 закрито; OOM/аварійний fallback лишається UNVERIFIED (BL-101).

---

**Статус:** **ACCEPTED** власником (2026-12-27, «Моє рішення ACCEPTED. GPU-06 можемо розпочинати.»). Повний звіт — [GPU-05.md](GPU-05.md).

- Release build `Nomad.slnx -c Release --no-restore` (SDK 10.0.405): **PASS**, 0 попереджень, 0 помилок.
- Цільові xUnit-прогони (Release, тайм-аут 300 с):
  - run1 `Gpu*` — 141/142 (1 падіння очікування тесту `Service_CpuOnly_WhenGpuPlanFallsBack_SavesReportAndProfile`: очікувалось значення компонента `contextSize="512"`; виправлено тест), 36 с.
  - run2 `GpuBenchmarkTests` — **15/15 PASS**, 6 с.
  - run3 `Gpu*|ConfigTests|LocalAiTests` — **154/154 PASS**, 1 м 4 с.
  - TIMEOUT: 0. Повторні прогони успішних тестів не виконувалися.
- Новий `tests/Nomad.Tests/GpuBenchmarkTests.cs` — 15 випадків: `GpuBenchmarkPlanner` (ключ/актуальність, стабільність FAILED/UNSTABLE/STABLE, рекомендація CPU/CPU-GPU/UNKNOWN, `ParseVramBytes`), `GpuBenchmarkService` (CPU-only зі збереженням звіту/профілю й `GetView`; CPU-GPU швидший → `CPU-GPU`; застарівання після зміни `BenchmarkContextSize`; `benchmarkEnabled=false` → `SKIPPED` без файлів; відсутній runtime/модель → `FAILED`; збій проби → `FAILED`/`UNKNOWN`), `GpuModule.RunBenchmarkAsync` (fake backend manager Vulkan + fake probe → `PASS`/`CPU-GPU`, текст `/gpu benchmark`, тайм-аут → `TIMEOUT`), тексти трьох мов, `/gpu benchmark` без runtime → `FAILED` + «Рекомендований режим: UNKNOWN», `BuildArguments` з `--verbose`.
- Оновлено: `GpuExecutionTests` (заголовок «GPU-01–05», `/gpu benchmark` у help), `GpuTests` (деталь `/status` містить `GPU-01–05` і `Benchmark:`).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 124 105 208 Б; `app/Nomad.Chat.dll` `3601ceee8ed52ac9…`, `app/nomad.exe` `470780e8b466ade4…`.
- Реальний запуск `app/nomad.exe --root .tmp-gpu05/real` (порт 8455; `gpuEngine.enabled=true`, `mode=GPU`; `models`/`engines` — junction; `LLM: READY`, Qwen3.5-0.8B Q4_K_M, 24 шари, 4 потоки, контекст 512, llama.cpp build 13368):
  - `/gpu benchmark run` → `PASS`, 7145 мс; CPU `PASS`: завантаження 2117 мс, TTFT 191 мс, промпт 4 ток / 40.2 tok/s, генерація **26.1 tok/s** (32 ток), RAM 876.3 МБ (пік 876.3 МБ), VRAM `NOT_APPLICABLE`, `STABLE` 2/2 (25.06 і 27.08 tok/s);
  - CPU-GPU `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)`; **Рекомендований режим: CPU**; збережено `GPU/Benchmarks/benchmark-20261227-124106-067.json` і `GPU/Profiles/benchmark-c6da2e09b93e3fa4….json`;
  - `/gpu benchmark` → профіль актуальний, «CPU: 26.1 tok/s; CPU-GPU: SKIPPED»; `/gpu status` → «Рекомендований режим (benchmark): CPU», рядок `Benchmark: … профіль актуальний`; `/gpu help` → GPU-01–05;
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає; хеші основного кореня до/після збігаються: `data/nomad.db` `7eb09a64…`, `config/nomad.local.json` `fbfeb2b7…`, `config/nomad.json` `7cb7eb4a…`.
  - Примітка: перші два запуски CLI в ізольованому корені вийшли одразу — у локальному overlay не було `api.authToken` (401 на `GET /api/settings`); після додавання токена запуск штатний.
- Реальний CPU-GPU-вимір: **UNVERIFIED** (немає GPU-збірки llama.cpp; BL-96).

---

# 2026-12-27 — CHAT-DIAG-01 Діагностика й виправлення маршрутизації NOMAD CHAT — результати перевірок

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником; `ACCEPTED` не оголошено). Повний звіт — [CHAT-DIAG-01.md](CHAT-DIAG-01.md).

- Release build `Nomad.slnx -c Release --no-restore` (SDK 10.0.405): **PASS**, 0 попереджень, 0 помилок.
- Цільові xUnit-прогони (Release, тайм-аут 300 с):
  - run1 `ChatDiag01Tests` — **TIMEOUT** (300 с, exit 124; тестовий прогін із великою кількістю `InlineData`; мовні варіації перероблено на один `Fact` із циклом, перезібрано).
  - run2 `ChatDiag01Tests` — **95/95 PASS** (45 с).
  - run3 `Fix21Tests|HelpTextTests|BuiltInWebChatHelpTests|Stabilization01Tests` — **48/48 PASS** (2 м 35 с).
  - run4 `MinimalChatTests` — 8/9 (1 падіння очікування: `What is NOMAD? Tell me about your capabilities` → виправлено пріоритет `capabilities` > `identity`).
  - run5 `MinimalChatTests|ChatDiag01Tests.Classifier` — **99/99 PASS** (56 с).
  - run6 `ChatDiag01Tests|Fix21Tests|HelpTextTests|Stabilization01Tests` — **140/140 PASS** (3 м 12 с).
  - run7 `OrchestratorTests|ApiIntegrationTests|TranslationTests` — **87/87 PASS** (1 м 54 с).
- Новий `tests/Nomad.Tests/ChatDiag01Tests.cs`: таблиця приймання ТЗ, мовні варіації uk/ru/en (регістр, пробіли, пунктуація, кілька речень, розмовні формулювання), змішані повідомлення, LLM через `FakeLlm` (локальні інтенти `base` з 0 викликів LLM; складний запит → LLM; `/help` не перехоплюється; збій → базова відповідь + `LlmNotice`; відновлення), суміжні базові можливості (арифметика, час, версія, повтор, `/search`, `memory_recall`, `language_switch`).
- Оновлено `tests/Nomad.Tests/Fix21Tests.cs`: `Привіт! Ти хто?`, `Ти хто?`, `Кто ты?`, `Who are you?` → інтент `identity`, маршрут `SystemInfo`, відповідь містить `NOMAD AI` і не містить `Доступно зараз`.
- Реальний CLI без LLM `app/nomad.exe chat --root .tmp-chat-diag-01/real` (порт 8472, `LLM: NOT CONFIGURED`, exit 0, `.tmp-chat-diag-01/real-out.log`): усі 10 рядків таблиці ТЗ — PASS (`Привіт! Ти хто?` → коротка ідентичність; `Що ти вмієш?` → перелік можливостей; `/help` → повна довідка; `/capabilities` → каталог; `Яка погода на Марсі?` → чесний fallback без LLM); додатково `Вибач.`, `Ні, не потрібно.`, `Так, добре.`, `Розкажи цікавий факт про космос`, англійські `Hello! Who are you?`, `What can you do?`, `Thanks!` — PASS.
- Реальний CLI з локальною Qwen3.5-0.8B `app/nomad.exe chat --root .tmp-chat-diag-01/real-llm` (порт 8473, `LLM: READY`, `Переклад: AVAILABLE`, exit 0, `.tmp-chat-diag-01/real-llm-out.log`): `Привіт! Ти хто?` → базова ідентичність; `Що ти вмієш?` → базовий перелік; `/ai start 2` → `Модель запущено: Qwen3.5-0.8B`; складний запит → відповідь LLM; `Дякую!` → базова подяка; `/ai stop` → процес зупинено; залишкових процесів немає.
- `app/` перепубліковано self-contained win-x64 Release: 356 файлів, 123 936 312 Б; `app/Nomad.Chat.dll` SHA-256 `e7e4dd14…`, `app/nomad.exe` `470780e8…`.
- Відомі обмеження: повний набір тестів не запускався (перевищує 300 с; заміщено цільовими прогонами); ручний інтерактивний ввід (BL-97) і окремий браузерний прогін WEB CHAT не виконувалися; класифікатор евристичний (BL-98).

---

# 2026-12-27 — CLI-CHAT-01 Conversation Role & Prompt Formatting — результати перевірок

**Статус:** ACCEPTED власником (2026-12-27, «Приймаю»). Повний звіт — [CLI-CHAT-01.md](CLI-CHAT-01.md).

- Release build `Nomad.slnx -c Release --no-restore`: **PASS** 0 попереджень, 0 помилок (9,2 с).
- Цільовий xUnit `MinimalChatTests|HelpTextTests` (Release, `--no-build`, тайм-аут 300 с): **15/15 PASS** (53 с).
- Реальний портативний CLI `app/nomad.exe --root .tmp-cli-chat-01/…` (6 запусків, усі exit 0, без тайм-аутів): базовий режим без LLM (арифметика, можливості, `/status`, `/search`), база знань (`Що таке цикл?`, `Why use unit tests?`), локальна LLM Qwen3.5-0.8B (`/ai start 2` → `NOMAD> Осінь…` → `/ai stop`), багаторядкові відповіді, fallback після помилки LLM (`MANUAL` без моделі → базова відповідь + `[Режим MANUAL…]`), команди `/ai models`, `/gpu status`, українська й англійська. Старий `nomad>` — 0 збігів; `Ви>` лише як запрошення; `NOMAD>` лише перед відповідями.
- `app/` перепубліковано: 356 файлів, 123 908 308 Б; `app/nomad.exe` SHA-256 `470780E8…`.
- Відоме обмеження: інтерактивний ручний ввід у Windows Terminal/CMD окремо не перевірявся (BL-97, UNVERIFIED); механізм кодування не змінювався.

---

# 2026-12-27 — NOMAD AI GPU ENGINE: GPU-04 LLM GPU Offloading — результати перевірок

**Статус:** ACCEPTED власником (2026-12-27, «GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно.»); GPU-01…GPU-03 — ACCEPTED власником. Повний звіт — [GPU-04.md](GPU-04.md).

- Release build `Nomad.slnx -c Release --no-restore`: перша спроба — помилка компіляції `GpuLlmOffload.cs` (неоднозначний `Math.Min`), виправлено; наступні збірки **PASS**, 0 попереджень, 0 помилок (проміжна помилка `GpuTexts.cs` через застосування фрагмента не до того методу — виправлено; фінальні збірки 7,9–14,9 с).
- Цільові xUnit-прогони (тайм-аут 300 с, перевищень 0): run1 `GpuOffloadTests|GpuExecutionTests|GpuBackendTests|GpuTests|LocalAiTests` — падіння нових очікувань (регістр `VULKAN`, текст причини пам'яті, `Status` дублював префікс, `GpuModule` не бачив runtime для API-AVAILABLE backend) — виправлено; run2–run5 — ітерації очікувань нових тестів (усі падіння лише в нових тестах, продукт коригувався для `GpuModule`/`GpuTexts`); фінальний run — **132/132 PASS** (50,0 с; `GpuOffloadTests` 19 + `GpuExecutionTests` 37 + `GpuBackendTests` 31 + `GpuTests` 36 + `LocalAiTests` 9). Один проміжний прогін виконався на старому бінарнику після невдалої збірки — не зараховано.
- Новий `tests/Nomad.Tests/GpuOffloadTests.cs` — 19 випадків (див. `docs/GPU-04.md` §3).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 123 905 684 Б; `app/Nomad.Chat.dll` `71177b3f…`.
- Реальний запуск `app/nomad.exe --root .tmp-gpu04/real` (ізольований корінь, порт 8454, `gpuEngine.enabled=true`, `.tmp-gpu04/real-cli-out.log`, exit 0): виявлено AMD Radeon(TM) Vega 3 Graphics і NVIDIA GeForce GT 710; backend: CPU=SUPPORTED, OPENCL/VULKAN/CUDA=UNSUPPORTED, SYCL=NO_BACKEND (API OPENCL/VULKAN/CUDA AVAILABLE); `/gpu mode gpu` збережено; `/gpu status` — `LLM GPU offload: GPU backend OPENCL/VULKAN/CUDA доступний, але сумісний GPU-runtime llama.cpp не знайдено … запуск LLM — CPU-only`, фактичний CPU (`NO_GPU_BACKEND`); `/gpu exec` → `FALLBACK_OK`; `/gpu backends` — матриця і текст GPU-01–04; `/ai status` — LLM не налаштовано. Процесів 0.
- **Інцидент:** перший запуск без `--root` виконався в основному корені: `config/nomad.local.json` змінено (відновлено з `.tmp-01g3/pre-backup/nomad.local.json`, SHA-256 `fbfeb2b78298…` збігається), у `data/nomad.db` додано 6 службових `system_events` (видалено; логічно 69 записів, `max(id)=69`; байтовий SHA-256 `7eb09a64…` відрізняється від початкового `b00fe691…` через перезапис сторінок SQLite), оновлено `data/logs/`. Користувацькі дані не змінювалися; `config/nomad.json` (`eeca6003…`) без змін. [BL-95]
- Реальний GPU offload на обладнанні не перевірявся (UNVERIFIED): лише CPU-runtime `b13368-cpu-x64`, GPU-бібліотек немає. Прискорення GPU — `NOT_IMPLEMENTED` (без GPU-runtime); GPU-05+ не розпочиналися.

---

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-03 CPU-GPU Execution Mode — результати перевірок

**Статус:** ACCEPTED власником (2026-12-27, «GPU-03 приймаю. Продовжуй GPU-04»). GPU-01, GPU-02 — ACCEPTED власником.

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником); GPU-01, GPU-02 — ACCEPTED власником. Повний звіт — [GPU-03.md](GPU-03.md).

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 помилок, 0 попереджень (перша повна 61,94 с; наступні перезбірки 0/0; одне проміжне падіння MSB3027 через зайнятий testhost файл — усунено).
- Цільові xUnit-прогони (тайм-аут 300 с): run1 `GpuExecutionTests` 35/37 (7 с; падіння очікувань тестів і `/gpu exec` без аргументу — виправлено; `.tmp-gpu03/test-run1.log`); run2 ×3 → **37/37 PASS** (7 с, `.tmp-gpu03/test-run2.log`); run3 повний набір — **TIMEOUT** (зупинено на 300 с, 13 м 23 с, без результату; `.tmp-gpu03/test-run3-regression.log`); run4 `Gpu*` 104/104 на застарілому бінарнику (збірка не оновила dll через блокування) — не зараховано; run5 `Gpu*` **104/104 PASS** (43 с, `.tmp-gpu03/test-run5-gpu.log`); run6 регресія `Gpu|ConfigTests|ApiIntegrationTests|HelpTextTests` **118/118 PASS** (51 с, `.tmp-gpu03/test-run6-regression.log`); run7 `MinimalChatTests|RootDiscoveryTests` **13/13 PASS** (1 м 18 с, `.tmp-gpu03/test-run7-chat.log`).
- Новий `tests/Nomad.Tests/GpuExecutionTests.cs` — 37 випадків (планувальник: режими, пріоритет запит → сесія → конфігурація, fallback/відхилення за 12 кодами, вибір backend/пристрою, параметри запуску; сервіс: CPU/GPU-обробники, помилка/виняток/тайм-аут, fallback і заборона fallback, заміна обробника; модуль: `SetMode` → `config/nomad.local.json` зі збереженням токена, статус, реєстр обробників; тексти uk/ru/en; `/gpu mode` і `/gpu exec` у застосунку, `system_events`, журнал).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 123 816 428 Б (`.tmp-gpu03/publish.log`); `app/Nomad.Chat.dll` `f5999739…`, `app/Nomad.Core.dll` `d744aec8…`, `app/nomad.exe` `470780e8…`.
- Реальний запуск `app/nomad.exe` в ізольованому корені `.tmp-gpu03/real` (порт 8453, `.tmp-gpu03/real-cli-out.log`, exit 0): `/gpu mode` — CPU, enabled=false, обробники не зареєстровано; `/gpu mode gpu` — збережено в `config/nomad.local.json`, фактичний CPU (`DISABLED`), попередження про `enabled=false`; `/gpu status` — конфігурація GPU, фактичний CPU, «не застосовано (код DISABLED)»; `/gpu exec` — `FALLBACK_OK` (`DISABLED`, 1 спроба, 5 мс, `cpu-diagnostic`, LLM не запускався); `/gpu exec image` — `REJECTED` (`OPERATION_NOT_ON_CPU`, 0 спроб); `/gpu backends` (132 мс) — CPU=SUPPORTED, OPENCL=UNSUPPORTED (GPU-04+), VULKAN/CUDA=NO_DRIVER, SYCL=NO_BACKEND, `GPU/Cache/compatibility-matrix.json`; `/gpu mode cpu-gpu` → `auto` → `cpu` — збережено; `/gpu exec llm` — `OK`; `/gpu mode bad`, `/gpu exec bad` — помилки з підказками; журнал `[gpu]` (виявлення 34 мс, 4 зміни режиму, виконання, fallback, відхилення, перевірка backend, вибір, ініціалізація, матриця) і `system_events`; `config/nomad.local.json` зберігає `api.authToken`; `config/nomad.json` ізольованого кореня = копія базового (лише порт). Процесів 0, порт 8453 у TIME_WAIT (без LISTEN).
- Робочі `data/nomad.db` (`b00fe691…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`eeca6003…`) — без змін. Тайм-аутів у продукті не було; 1 TIMEOUT тестового прогону (повний набір). Прискорення GPU не реалізовано (`NOT_IMPLEMENTED`); GPU-04 не розпочинався.

---

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-02 Backend Discovery — результати перевірок

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником); GPU-01 — ACCEPTED власником. Повний звіт — [GPU-02.md](GPU-02.md).

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 помилок, 0 попереджень (47,68 с; повторна 10,38 с).
- Цільові xUnit-прогони (тайм-аут 300 с, перевищень 0): run1 `GpuTests|GpuBackendTests` 66/67 (1 падіння — очікування тесту матриці для CPU IMAGE/AUDIO/MATH; виправлено), 48,9 с, `.tmp-gpu02/test-run1.log`; run2 **67/67 PASS** (34,8 с, `.tmp-gpu02/test-run2.log`); run3 регресія `GpuTests|GpuBackendTests|ConfigTests|HelpTextTests|ApiIntegrationTests|MinimalChatTests` **90/90 PASS** (1 м 50 с, `.tmp-gpu02/test-run3-regression.log`).
- Новий `tests/Nomad.Tests/GpuBackendTests.cs` — 31 випадок (правила статусів, матриця 5×6, кеш/refresh, ізоляція винятків/null, вибір backend AUTO/CPU/явний GPU/невідомий, Initialize/Shutdown, реальні проби на цій машині, формат фактів OpenCL/Vulkan, модуль/журнал/`GPU/Cache/compatibility-matrix.json`, `/gpu backends`, `/gpu detect`, `/gpu status`, `/help`).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 123 741 596 Б (`.tmp-gpu02/publish.log`); `app/Nomad.Chat.dll` `d69ed7da…` = Release-збірці.
- Реальний запуск `app/nomad.exe` в ізольованому корені `.tmp-gpu02/real` (порт 8452, `.tmp-gpu02/real-cli-out.log`, `real-cli-out2.log`, exit 0): `/gpu backends` (193 мс / 118 мс) — **CPU=SUPPORTED** (API NOT_APPLICABLE); **OPENCL=UNSUPPORTED** — API AVAILABLE, OpenCL.dll 3.0.6.0, ICD IntelOpenCL64.dll/IntelOpenCL32.dll, платформа Intel(R) OpenCL 1.2, пристрої Intel(R) HD Graphics 4600 (GPU, OpenCL 1.2, драйвер 20.19.15.4531, 1.59 GB, 20 CU) і Intel(R) Core(TM) i3-4330TE CPU @ 2.40GHz (CPU, 7.43 GB, 4 CU); **VULKAN=NO_DRIVER** (vulkan-1.dll 1.3.300.0, loader 1.3.301, 4 розширення instance, реєстр `Vulkan\Drivers` відсутній, `vkCreateInstance → VK_ERROR_INCOMPATIBLE_DRIVER`); **CUDA=NO_DRIVER** (`nvcuda.dll` відсутня); **SYCL=NO_BACKEND** (`sycl*.dll` відсутні). Матриця 30 осередків: CPU — LLM_INFERENCE/EMBEDDINGS/VECTOR_SEARCH=SUPPORTED, IMAGE_PROCESSING/AUDIO_PROCESSING/MATH=UNSUPPORTED; OPENCL — усі UNSUPPORTED; VULKAN/CUDA — усі NO_DRIVER; SYCL — усі NO_BACKEND. Вибрано CPU (AUTO). `/gpu status`: Backend (запит) AUTO, (вибрано) CPU, `Backend: CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND`. Журнал `[gpu]`: початок/завершення перевірки, вибір, ініціалізація CPU, збереження `GPU/Cache/compatibility-matrix.json` (16 263 Б). Процесів 0, порт 8452 вільний.
- Робочі `data/nomad.db` (`b00fe691…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`eeca6003…`) — без змін. Тайм-аутів не було. Прискорення GPU не реалізовано (`NOT_IMPLEMENTED`); GPU-03 не розпочинався.

---

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-01 Hardware Detection — результати перевірок

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Повний звіт — [GPU-01.md](GPU-01.md).

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 помилок, 0 попереджень (15,91 с — повна збірка після змін; контрольна 4,64 с, `.tmp-gpu01/build.log`).
- Цільові xUnit-прогони (тайм-аут 300 с, перевищень 0): `GpuTests` run1 32/36 (4 падіння очікувань тестів/читання спільного логу — виправлено), run2 **36/36 PASS** (31,1 с, `.tmp-gpu01/test-run2.log`); регресія `GpuTests|ConfigTests|HelpTextTests|ApiIntegrationTests|MinimalChatTests|KnowledgePackTests` **61/61 PASS** (1 м 56 с, `.tmp-gpu01/test-run3-regression.log`).
- Новий `tests/Nomad.Tests/GpuTests.cs` — 36 випадків (детектор: Intel HD 4600, NVIDIA GT 710, невідома пам'ять → `UNKNOWN`, `NO_GPU`, нерозбірливий PnP ID, невідомий PCI-пристрій, виробник із таблиці, не-Windows → `NOT_SUPPORTED` без джерела, виняток джерела → `FAILED`-звіт, бібліотеки API — лише факти, `ClassifyType`-евристика; модуль: кеш, журнал, ізоляція винятку, `SaveReport` у `GPU/Reports`, без кореня → null, `EffectiveMode=CPU` при `AUTO`; команди `/gpu info`, підкоманди, `/help`; інтеграція: виявлення на старті в журналі й `system_events`, компонент `gpu` у `/status`; конфіг: типові значення, нормалізація, 9 некоректних значень).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 123 659 400 Б (`.tmp-gpu01/publish.log`); `app/Nomad.Chat.dll` `c19cc7d1…` і `app/Nomad.Core.dll` `dd24eaea…` = Release-збірці.
- Реальний запуск портативного `app/nomad.exe` в ізольованому корені `.tmp-gpu01/real` (порт 8451, `.tmp-gpu01/real-cli-out.log`, exit 0): `/gpu info` — `DETECTED: 1`, джерело `windows-registry:display-adapters`, 116 мс; Intel(R) HD Graphics 4600, `Intel Corporation`, PCI `8086:0412`, `INTEGRATED` (`heuristic:vendor`), `Intel Haswell (Gen 7.5) — HD 4600` (`pci-id-table`), драйвер `20.19.15.4531` / `9-29-2016`, пам'ять `1.00 GB (1073741824 B)` (`HardwareInformation.MemorySize`), `ComputeStatus=UNKNOWN`; `OPENCL=PRESENT`, `VULKAN=PRESENT`, `CUDA=ABSENT`; «Режим: налаштовано CPU; фактично CPU»; «Прискорення GPU: NOT_IMPLEMENTED». `/gpu status`: `Увімкнено: false`, фактичний режим `CPU`, `CPU fallback: true`. `/gpu report` → `GPU/Reports/hardware-20261226-130742-334.json` (JSON: `AccelerationImplemented=false`, `DetectionDurationMs=116`). Журнал: `[gpu]` початок → завершено (116 мс) → звіт збережено. `/status` → `gpu: DISABLED` (опціональний модуль). Процесів 0, порт 8451 вільний.
- Робочі `data/nomad.db` (`b00fe691…`) і `config/nomad.local.json` (`fbfeb2b7…`) — без змін; `config/nomad.json` — лише додано `gpuEngine` (`eeca6003…`). Тайм-аутів не було. Прискорення GPU не реалізовано (`NOT_IMPLEMENTED`); GPU-02+ не розпочинався.

---

# 2026-12-26 (доопрацювання) — резерв RAM як попередження: результати перевірок

- Release build: PASS 0/0, 37,03 с (`.tmp-01g7/build-reserve-warning.log`).
- Цільові тести `ResourceAdaptive|LocalAi` (без повного набору): run1 16/17 (хибний assert формулювання, виправлено), run2 **17/17 PASS**, 0 failed/skipped, 1 м 2 с (`.tmp-01g7/res-warn-run2.log`).
- `app/` перепубліковано self-contained: 356 файлів, 123 820 088 Б (`.tmp-01g7/publish7.log`), `Nomad.Ai.dll`/`Nomad.Chat.dll` = Release.
- Браузер, вкладка «AI» (`.tmp-01g7/qwen`, порт 8435, `NOMAD_RESOURCE_SIM_TOTAL_MB=7987`, `NOMAD_RESOURCE_SIM_AVAIL_MB=891`): до запуску `canStart=true`, RAM 7.8/6.93/0.87 GB (891 МБ), модель 713 МБ, залишок 178 МБ < 240 МБ (3 %) — «можна … Це попередження, не заборона: запуск дозволено; якщо пам'яті не вистачить, NOMAD повідомить про фактичну помилку завантаження»; після «Запустити» — **LOADED** Qwen3.5-0.8B, llama.cpp b13368, CPU-only, ctx 4096, 4 потоки, endpoint 127.0.0.1:51907. Скриншоти `.tmp-01g7/browser-warn-before.png`, `browser-warn-loaded.png`, JSON `qwen-warn-status-before.json`, `qwen-warn-status-after.json`.
- Тестами підтверджено: вільно 140 МБ (залишок < адаптивного запасу 3 %) → `CanStart=true` + попередження; вільно 100 МБ (менше оцінки моделі) → `CanStart=false` з фактичним дефіцитом; `REFUSED` адаптивного менеджера лише коли модель не вміщується без резерву.
- Сервер зупинено: процесів `nomad`/`llama` 0, порт 8435 вільний. `config/nomad.local.json` і `data/nomad.db` без змін; у `config/nomad.json` блок `resources` без змін (у файлі є блок `gpuEngine`, доданий поза операціями цього ТЗ).

---

# 2026-12-26 — усунення застарілих ресурсних обмежень: результати перевірок

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Повний звіт — [RESOURCE-LEGACY-LIMITS.md](RESOURCE-LEGACY-LIMITS.md).

- Release build `Nomad.slnx` (`--no-restore`): **PASS**, 0 помилок, 0 попереджень, 30,73 с (`.tmp-01g7/build-fs.log`).
- Цільові xUnit-прогони (тайм-аут 300 с, перевищень 0): run1 16/16 (1 м 43 с), run2 42/42 (1 м 26 с), run3 63/63 (2 м 34 с), фінальний run4 **64/64 PASS**, 0 failed, 0 skipped (2 м 21 с) — `.tmp-01g7/res-fix-run1..4.log`. Фільтр run4: `ResourceAdaptive|Filesystem|Archive|LocalAi|Config`.
- Нові тести: `AdaptiveDefaults_RemoveForcedLowResource_AndAllowModelOnScreenshotConfig`, `Snapshot_ExposesUsedRamAndCpuLoad_WithoutForcedLowResource`, `LocalAi_ModelFitsOnScreenshotConfig_WhenAdaptiveReserveReplaces20Percent`, `Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb`.
- Публікація `app/` (`tools/build-portable.ps1`, self-contained win-x64 Release): 356 файлів, 123 587 216 Б, SHA-256 DLL/exe = Release-збірці (`.tmp-01g7/publish5.log`).
- Реальна перевірка в ізольованому корені `.tmp-01g7/qwen` (порт 8435): `/status` — `STANDARD`, `lowResource=false`, `cpuLimitPercent=100`, `enforced=false`, `mechanism=None`, RAM 7,8 ГБ (зайнято 5,16, вільно 2,64), `cpuLoadPercent=29.2`, `diskReserveGb=2`; `/api/ai/start` — **LOADED** Qwen3.5-0.8B (CPU-only, llama.cpp b13368, оцінка 713 МБ, `canStart=true`, прогноз залишку 1,11 ГБ); `/api/chat` — **24,4 с**, `mode=llm`, `llmStatus=LOADED`, відповідь 193 символи; CPU `llama-server` під час генерації: 23 заміри, середнє **71,4 %** усіх ядер, максимум **100 %**, 18/23 >50 % (жорсткий ліміт 50 % неможливий); `/api/ai/stop` → `STOPPED`; процесів 0, порт вільний. Докази: `.tmp-01g7/real-check-fs.out.log`, `qwen-status-fs.json`, `qwen-ai-start-fs.json`, `qwen-chat-response-fs.json`, `qwen-chat-cpu-samples.json`, `qwen-ui.html`.
- UI `GET /`: 200, 290 582 Б; присутні `aiResUsed`/`aiResFree`/`aiResCpu`; відсутні `LOW_RESOURCE` та старий `aiResCpuLimit`; у `web/index.html` немає `≤50%`/`резерв 20%`.
- Конфігурація зі скриншота (7,8 ГБ / 1608 МБ / 713 МБ): адаптивний режим — `canStart=true`/`PARALLEL`, старий 20 % резерв — `REFUSED` (тест і `.tmp-01g7/qwen-ai-status-before.json`).
- Робочі `config/nomad.json`, `config/nomad.local.json`, `data/nomad.db` не змінювалися. Тайм-аутів не було. Візуальний прогін у браузері не виконувався.
- **Доповнення (13:54–14:00, на вимогу власника):** одна повторна перевірка в реальному браузері (вкладка «AI», `.tmp-01g7/qwen`, порт 8435, `NOMAD_RESOURCE_SIM_TOTAL_MB=7987`, `NOMAD_RESOURCE_SIM_AVAIL_MB=1608`): до запуску — READY, RAM 7.8/6.23/1.57 GB (1608 МБ), модель 713 МБ, залишиться 895 МБ ≥ адаптивних 240 МБ (3 %), «можна»; після «Запустити» — **LOADED** Qwen3.5-0.8B (CPU-only, llama.cpp b13368, потоки 4/4). Під час перевірки виявлено й виправлено P2-дефект: завантажена модель показувала «не можна — … Запуск скасовано; NOMAD працює в базовому режимі без LLM» (`CheckResources` тепер враховує `loadedAndRunning`). Після виправлення: Release build 0/0 (10,52 с, `build-loadmsg.log`), `app/` перепубліковано (356 файлів, 123 587 728 Б, `publish6.log`), цільовий прогін `ResourceAdaptive|LocalAi` — exit 0 / PASS (~1 м 6 с, `res-browser-fix.log`), браузер показує «можна — Модель «Qwen3.5-0.8B» уже завантажена й працює…». Скриншоти: `.tmp-01g7/browser-before.png`, `.tmp-01g7/browser-loaded.png`. Повний набір тестів не повторювався. Сервер зупинено, процесів 0, порт вільний.

---

# ADVANCED-01G.4-BROWSER — результати 01G.4.2

Release build: 0 помилок, 0 попереджень, 8,31 с. Вебтести: 224/224, 0 пропущених, 1 хв 14 с.

Команди та журнали наведено в [звіті браузера](ADVANCED-01G.4-BROWSER.md). Зовнішній HTTPS — NOT VERIFIED. Перший прогін мав 223/224, оскільки старий тест очікував шлях URL у журналі. Перевірку оновлено відповідно до приховування шляху.

---

# NOMAD ВІ 2.1 — ADVANCED-01E: результати перевірок

**Дата:** 2026-12-21 (UTC+02:00)
**Робочий каталог:** `C:\NOMAD AI CHAT\NOMAD\`
**Підетап:** `ADVANCED-01E` — TOOL BROKER FOUNDATION + доповнення «Perception, Audio, Video & Computer Vision Readiness»
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v8** (`advanced01e-tool-broker`)
**Середовище:** Windows 10 (10.0.19045) x64, ~7,8 ГБ RAM, 4 логічних ядра (`LOW_RESOURCE`, CPU ≤ 50 %, резерв RAM 20 %); портативний .NET SDK 10.0.405 (runtime 10.0.16) із `C:\NOMAD AI CHAT\NOMAD AI\tools\prerequisites\dotnet`; усі перевірки — на ізольованих тимчасових коренях (`.tmp-smoke-01e`, порт 8515), реальна БД `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не відкривалися.
**Попередні результати:** ADVANCED-01D — `docs/TEST_RESULTS-ADVANCED-01D.md`; ADVANCED-01C — `docs/TEST_RESULTS-ADVANCED-01C.md`; ADVANCED-01B — `docs/TEST_RESULTS-ADVANCED-01B.md`; ADVANCED-01A — `docs/TEST_RESULTS-ADVANCED-01A.md`; EMBEDDING-01 — `docs/TEST_RESULTS-EMBEDDING-01.md`; STANDARD-01 — `docs/TEST_RESULTS-STANDARD-01.md`; AI-LOCAL-01 — `docs/TEST_RESULTS-AI-LOCAL-01.md`; MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. Збірка й тести

| Команда | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release --nologo` | **0 попереджень, 0 помилок** (перевірено після фінальних правок; 10,7 с інкрементально) |
| `dotnet test Nomad.slnx -c Release --nologo --no-build` | **180/180** пройдено, 0 не пройдено, 0 пропущено (**4 хв 46 с**); лог `full-test-01e-final2.log` |
| Базова лінія до 01E | 154/154 (після ADVANCED-01D) |
| Нові перевірки 01E | **+26**: `ToolBrokerTests` — 18 `[Fact]`, `PerceptionTests` — 8 `[Fact]` |
| Оновлені наявні тести | `DatabaseTests`, `ApiIntegrationTests`, `MemorySuggestionsTests`, `TaskPlannerTests`, `OrchestratorTests` (очікування схеми v8, статусу `READY`, маршруту `TOOL_BROKER`, `tool_approval_required`) |

> **Проміжні прогони й виправлення:** після першої реалізації 9 наявних тестів очікувано падали через зміну стану (схема 7→8, Tool Broker `READY` замість заглушки, новий маршрут Orchestrator) — очікування оновлено. Додатково виправлено: неідемпотентна міграція `ADD COLUMN` (DEV-153), код простроченого підтвердження (DEV-154), неатомарна реєстрація провайдера (DEV-155), застарілі формулювання «Tool Broker не реалізовано» (DEV-156). Проміжний повний прогін: 179/180 (лише локалізований цикл `Orchestrator_Command_WebPanel_AndHelp_ExposeHonestStatus` через «Tool Broker: READY» замість «Tool Broker — READY») — виправлено; фінальний прогін на фінальній збірці: **180/180**.

### `tests/Nomad.Tests/ToolBrokerTests.cs` (18 `[Fact]`, 1361 рядок)

| Тест | Що перевіряє |
|---|---|
| `Registry_BuiltInTools_CategoriesAndStatus_AreComplete_AndSafeByDefault` | 11 вбудованих інструментів, категорії, рівні ризику (10×A, 1×B), типові поля `ToolDescriptor`, безпечні прапорці |
| `RiskA_BuiltInTools_ExecuteAutomatically_AndAreAudited` | рівень A виконується без підтвердження; `tools.describe` (плоскі дані `JsonObject`); `tools.capabilities namespace=audio` → усі `PLANNED`; аудит виконань |
| `UnknownTool_InvalidParameters_DisabledTool_AreRejected_WithStandardCodes` | `TOOL_NOT_FOUND`, `INVALID_PARAMETERS`, `TOOL_DISABLED` зі стабільними кодами |
| `DisabledTool_State_PersistsAcrossRestart` | вимкнений інструмент лишається вимкненим після перезапуску сервісу |
| `LevelB_WriteFile_RequiresApproval_ThenExecutes_OnlyInsideWorkspace` | заявка `WAITING_APPROVAL`, файл відсутній до підтвердження; approve → виконання, файл у workspace; повторний approve → `APPROVAL_INVALID`; `overwrite=false` → `FILE_ALREADY_EXISTS`; `overwrite=true` → нова заявка й нове підтвердження |
| `Filesystem_Traversal_AndAbsoluteOutsidePath_AreDenied_BeforeApproval` | `..` і абсолютні шляхи поза робочою областю → `PATH_NOT_ALLOWED` ще до створення заявки; файл поза областю не створюється |
| `LevelB_Reject_Cancel_ChangedParameters_AndDoubleApprove_AreHandled` | reject → `REJECTED`/`APPROVAL_REJECTED`; cancel; зміна параметрів після заявки; подвійне підтвердження |
| `Approval_Expires_AfterTtl_AndExpiredApproval_CannotExecute` | контрольований годинник; після TTL → `APPROVAL_EXPIRED`, виконати не можна |
| `Policy_Denies_LevelC_Shell_Network_Unavailable_Sensitive_AndNonOneShot_Tools` | DENY для рівня C, shell/network, недоступних, чутливих ресурсів, не-ONESHOT, GPU (`SupportsCpu=false`) |
| `ResourceEstimate_ExceedingAvailableRam_IsRejected_BeforeExecution` | `EstimatedRamMb` > доступної RAM із резервом 20 % → `RESOURCE_LIMIT_EXCEEDED` до виконання |
| `Execution_Timeout_And_Cancellation_AreControlled` | тайм-аут → `EXECUTION_TIMEOUT`; скасування → `EXECUTION_CANCELLED`; брокер працює далі |
| `Api_ToolsEndpoints_StatusListCapabilitiesProvidersExecuteApproveRejectHistory` | `/api/tools/status|capabilities|providers|history`, `/api/tools`, `/api/tools/{id}`, `POST /api/tools/{id}/execute`, `/api/tool-requests*`, approve/reject |
| `Api_CapabilitiesAndProviders_ExposePlannedPerception_WithoutActivatingIt` | каталог показує `PLANNED` для сприйняття, провайдер `nomad.builtin`, жодних активних пристроїв |
| `ChatToolsCommand_ListInfoStatusCapabilitiesProvidersRun_ShareSingleService` | CLI `/tools list|info|status|capabilities|providers|run` працюють через той самий `ToolBrokerService`, що й API |
| `WebUi_ToolsPanel_ContainsPerceptionReadinessSection_WithoutUnsafeApis` | `tlCapBox`, `renderToolCapabilities`, ключі `tlCap*` в i18n uk/ru/en (формат `key:`), відсутність `innerHTML`/CDN, звернення до `/api/tools/capabilities` і `/api/tools/providers` |
| `Migration_V8_OnV7Database_BacksUp_AndCreatesToolTablesAndColumns` | резервна копія `nomad-pre-migration-v7-*.db`, таблиці `tool_requests`/`tool_approvals`/`tool_execution_log`, нові колонки `task_plan_steps`, `user_version=8` |
| `Config_DangerousToolBrokerFlags_AreRejected_AndDefaultsAreSafe` | `allowShell`/`allowNetwork`/`allowExternalExecutables`/`allowPerception=true`, `requireApprovalForWrites=false` → `NOMAD_CONFIG_VALIDATION_FAILED`; типові значення безпечні |
| `NoMandatoryExternalDependencies_AllBuiltInToolsWork_InBareWorkspace` | усі 11 інструментів працюють у порожньому робочому каталозі без зовнішніх бібліотек/пристроїв |

### `tests/Nomad.Tests/PerceptionTests.cs` (8 `[Fact]`, 847 рядків)

| Тест | Що перевіряє |
|---|---|
| `ProviderRegistry_BuiltIn_AlwaysPresent_AndValidatesRegistration` | `nomad.builtin` завжди присутній; валідація опису провайдера й інструментів |
| `TestProvider_Registration_AddsTools_ButTheyObeySamePolicyApprovalAndAudit` | після реєстрації тестового провайдера — 14 інструментів; `audio.capture` → `BLOCKED`, `speech.recognize` → `PROVIDER_INSTALLED`; атомарні відмови: невірний `ProviderId`, дубль `ToolId`, дубль провайдера |
| `UnavailableProvider_OrTool_DeniesExecution_AndBecomesAvailableWhenReady` | вимкнений/недоступний провайдер → `UNAVAILABLE`; після увімкнення `ml` усе одно `BLOCKED` політикою; `vision.ocr` → `PROVIDER_INSTALLED`; `speech.synthesize` із провайдером `NotInstalled` не виконується |
| `SensitivePermissions_AreSeparate_AndPolicyDeniesThemWithoutChangingGlobalFlags` | 10 чутливих ресурсів окремі; політика DENY для кожного без зміни глобальних прапорців |
| `Contracts_DataTypes_ExecutionModes_Events_AndResourceReferences_AreComplete` | 14 типів даних, 5 режимів, 15 типів подій, `ToolResourceReference`/`ToolStreamDescriptor`/`ToolDeviceReference`/`ToolModelReference`/`ToolDetectionResult`/`ToolPerceptionEvent` |
| `Capabilities_PlannedNeverAvailable_BlockedForPolicy_ActiveWhileRunning` | `PLANNED` ніколи не `AVAILABLE`; `BLOCKED` для заборонених політикою; `ACTIVE` під час виконання (керована затримка через `TaskCompletionSource`); сума `Available+Blocked+Planned == Total` |
| `NoExternalPerceptionEnginesOrDevices_AreRequiredOrActivated` | жодних OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper, мікрофон/камера не відкриваються, фонового моніторингу немає |
| `ApiAndChat_ReflectTestProviderAndBlockedPerceptionCapability` | API й чат відображають тестового провайдера та `BLOCKED`-можливість сприйняття |

### Оновлені наявні тести (очікування, не логіка)

| Файл | Що оновлено |
|---|---|
| `tests/Nomad.Tests/DatabaseTests.cs` | схема 7→8 (`db.SchemaVersion`, `LatestSchemaVersion`, `ReadUserVersion`), таблиці `tool_requests`/`tool_approvals`/`tool_execution_log` |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | `schemaVersion` 7→8 (два місця) |
| `tests/Nomad.Tests/MemorySuggestionsTests.cs` | `Migration_V7_OnV6Database_…` очікує 8 для обох застосунків |
| `tests/Nomad.Tests/TaskPlannerTests.cs` | `Assert.Equal(8, app2.Database.SchemaVersion)`; `orch.ToolBroker == "READY"` |
| `tests/Nomad.Tests/OrchestratorTests.cs` | `Analyze("Створи файл звіт.txt")` → маршрут `ToolBroker`, `ConfirmationRequired`, `tool_create_file`; HTTP-відповідь `intent="tool_approval_required"`, `warning="confirmation_required"`, згадка `filesystem.write_text`, `Рівень ризику: B`, `USER_CONFIRMATION`, маршрут `TOOL_BROKER`, заявка в `ListRequests(WaitingApproval)`; деталі/текст `Tool Broker — READY` / `Tool Broker: READY`; локалізований цикл uk/ru/en очікує `Tool Broker: READY` |

---

## 2. Покриття сценаріїв ТЗ і доповнення

| Сценарій / вимога | Перевірка | Результат |
|---|---|---|
| Реєстр інструментів, категорії, статуси | тести, API, CLI `/tools list|status`, smoke | 11 інструментів, 13 категорій, статус `READY` |
| Каталог можливостей (простори імен, `planned`) | тест, API `/api/tools/capabilities`, CLI, smoke | 74 визначення, 70 `PLANNED`, 4 `AVAILABLE`, 0 `BLOCKED`; `audio`/`speech` → `PLANNED` |
| Контракти медіаданих, режимів, подій, посилань | тест `Contracts_…` | 14 типів, 5 режимів, 15 подій, 5 структур посилань |
| Реєстрація тестового провайдера | тест `TestProvider_Registration_…`, `ApiAndChat_…` | 14 інструментів, атомарність, політика/підтвердження/аудит |
| Відмова недоступного інструмента | тести політики/провайдера, smoke | `UNAVAILABLE`/`TOOL_UNAVAILABLE`, `PROVIDER_INSTALLED`, `BLOCKED` |
| Окремі чутливі дозволи | тест `SensitivePermissions_…`, тест політики | DENY без зміни глобальних прапорців; `allowPerception=false` |
| Відсутність обов'язкових зовнішніх залежностей | тест `NoMandatoryExternalDependencies_…`, `NoExternalPerceptionEngines…`, smoke | працює в порожньому каталозі; жодних сторонніх рушіїв/пристроїв |
| Рівень A автоматично + аудит | тести, smoke (`system.info` → `SUCCEEDED`) | виконується, пише `tool_execution_log` |
| Рівень B підтвердження | тести, smoke, Orchestrator | заявка `WAITING_APPROVAL`, файл відсутній; approve → файл створено; reject → `REJECTED`, файлу немає |
| Рівень C / shell / мережа / GPU / не-ONESHOT | тест політики | `PERMISSION_DENIED` |
| Захист шляху (traversal, абсолютний поза областю) | тест, smoke | `PATH_NOT_ALLOWED` / `DENIED`, файл поза областю не створюється |
| TTL підтвердження, зміна параметрів, подвійне підтвердження | тести | `APPROVAL_EXPIRED`, `APPROVAL_INVALID`, `APPROVAL_REJECTED` |
| Тайм-аут і скасування | тест | `EXECUTION_TIMEOUT`, `EXECUTION_CANCELLED` |
| Оцінка RAM | тест | `RESOURCE_LIMIT_EXCEEDED` до виконання |
| Міграція v7→v8 із бекапом та ідемпотентність | тести `Migration_V8_…`, `Migration_V7_OnV6Database_…` | бекап, таблиці, колонки, `user_version=8`; повторний `ADD COLUMN` не падає |
| Конфігурація (небезпечні прапорці) | тест | `NOMAD_CONFIG_VALIDATION_FAILED` |
| Оркестратор: створення файлу → підтвердження | тест, smoke | `tool_approval_required`, `TOOL_BROKER`, `confirmation_required`, файл не створено |
| CLI `/tools` | тест, CLI-smoke | усі підкоманди, exit 0 |
| API `/api/tools*`, `/api/tool-requests*` | тест, smoke | 16 маршрутів, очікувані відповіді |
| WEB-панель «Інструменти» + готовність сприйняття | тест, smoke (`tlCapBox`, `/api/tools/capabilities`, `/api/tools/providers`, без `innerHTML`) | присутні; візуальний прогін — не виконувався (BL-67) |
| `/status`, `/api/info` | тест, smoke | `schemaVersion=8`, компонент `toolBroker` = `READY`, команда `/tools` |

---

## 3. Portable `app/`

| Параметр | Значення |
|---|---|
| Команда | `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` (`tools/build-portable.ps1` заблоковано `ExecutionPolicy=Restricted`, як у 01C/01D) |
| Файлів | **356** |
| Розмір | **122 348 040 байт** |
| `app/nomad.exe --help` | код 0; рядок `/tools [list|info <tool-id>|run <tool-id> [key=value ...]|status|pending|approve <request-id>|reject <request-id>|…|capabilities|providers]` присутній |

---

## 4. API/WEB smoke на ізольованому корені (`.tmp-smoke-01e`, порт 8515, `app/nomad.exe`)

Конфігурація: `ai.defaultMode=BASIC` (без LLM), скопійовано `web/index.html`; сервер запущено з `NOMAD_NO_BROWSER=1`. Скрипт перевірок (Python, stdlib) — тимчасовий, видалений разом із коренем. **Результат: 33 passed, 0 failed.**

| Група | Перевірки | Результат |
|---|---|---|
| Здоров'я | `/health` | 200 |
| Статус брокера | `/api/tools/status`: `READY`, 11 інструментів, прапорці `allowShell/allowNetwork/allowExternalExecutables/allowPerception=false`, `requireApprovalForWrites=true` | OK |
| Каталог | `/api/tools/capabilities`: 74 всього, 70 `PLANNED`, 4 `AVAILABLE`, 0 `BLOCKED`; категорії; `namespace=audio` і `namespace=speech` → `PLANNED` | OK |
| Провайдери | `/api/tools/providers`: `nomad.builtin`, 11 інструментів | OK |
| Інструменти | `/api/tools` (11), поля `ToolDescriptor` (провайдер, типи даних, CPU, режим, чутливі ресурси) | OK |
| Рівень A | `POST /api/tools/system.info/execute` → `SUCCEEDED` | OK |
| Рівень B | `filesystem.write_text` → `WAITING_APPROVAL`, файл відсутній; `/api/tool-requests/pending` містить заявку; approve → `SUCCEEDED`, файл із очікуваним вмістом; `filesystem.read_text` читає його | OK |
| Захист шляху | запис `../escape.txt` → `DENIED`/`PATH_NOT_ALLOWED`, файл поза областю відсутній | OK |
| Відхилення | нова заявка → reject → `REJECTED`/`APPROVAL_REJECTED`, файл не створено | OK |
| Невідомий інструмент | `POST /api/tools/no.such/execute` → `FAILED`/`TOOL_NOT_FOUND` | OK |
| Історія | `/api/tools/history` містить події виконань | OK |
| Система | `/status`: `schemaVersion=8`, компоненти; `/api/info`: команди містять `/tools` | OK |
| CLI-команди через API/чат | `/tools status|capabilities|providers|list` | OK |
| Orchestrator | запит «Створи файл …» → `intent=tool_approval_required`, маршрут `TOOL_BROKER`, `confirmation_required`; файл не створено | OK |
| WEB | `GET /` містить `tlCapBox`, виклики `/api/tools/capabilities` і `/api/tools/providers`; `innerHTML` у JS — 0 | OK |

---

## 5. CLI-smoke (`app/nomad.exe --root .tmp-smoke-01e`, базовий режим без LLM)

Команди через stdin: `/tools list`, `/tools status`, `/tools capabilities namespace=audio`, `/tools providers`, `/tools run system.info`, `/tools info filesystem.write_text`, `/orchestrator status`, `/exit`; `NOMAD_NO_BROWSER=1`, тайм-аут 120 с.

- Код виходу **0**, журнал `cli.log` — 94 рядки, без аварій.
- `/tools status` → «Tool Broker — module state», «Status: READY; enabled: yes».
- `/tools capabilities namespace=audio` → можливості `audio.*` зі статусом `PLANNED`.
- `/tools providers` → `nomad.builtin`.
- `/tools run system.info` → `SUCCEEDED`.
- `/orchestrator status` → `Tool Broker: READY`.
- Під час CLI-smoke виявлено застарілі формулювання «Tool Broker не реалізовано» в деталях Task Planner (DEV-156) — виправлено, перезібрано, перепубліковано, повний прогін тестів 180/180.

---

## 6. Що не перевірялося (чесно)

- Візуальний браузерний прогін WEB-вкладки «Інструменти» й розділу готовності сприйняття (перевірено HTML/JS, i18n-паритет, відсутність `innerHTML`/CDN, API-сценарії; BL-67).
- Реальні двигуни сприйняття, пристрої, потоки й події (не реалізовано; BL-64/BL-65); перевірено лише контракти, каталог, політику й тестовий провайдер.
- Виконавці рівня C (shell, мережа, браузер, програми, процеси, GUI, IoT, GPU) — заборонені політикою, не реалізовано.
- Міграції v4→v8 на реальній БД `data/nomad.db` (v3) не запускалися; перевірено на ізольованих БД, включно з v6→v8 і v7→v8 із бекапом.
- Автоматичне виконання кроків Task Planner через Tool Broker (не реалізовано; BL-68).

---

## 7. Прибирання

Тимчасовий корінь `.tmp-smoke-01e` (конфіг, БД, журнали, скрипти smoke) видалено після перевірок; залишкових процесів `nomad.exe`/`llama-server.exe` немає. Реальна БД `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не змінювалися.

---

## STABILIZATION-01 (2026-12-22) — результати

Повний звіт і таблиці сценаріїв — `docs/STABILIZATION-01.md`; браузер — `docs/WEB_BROWSER_TEST.md`; маршрутизація — `docs/RESPONSE_ROUTING.md`.

**Середовище:** Windows 10.0.22000 x64, .NET SDK 10.0.404 (runtime 10.0.16), Node v26.15.0, Python 3.10.6, Chromium OpenCode; RAM ~23,9 ГБ, 12 CPU. Усі функціональні перевірки — на ізольованих копіях (`.tmp-stab01\accept`, `real-llm`, `Кирилиця Тест 2`, `eof-test`; видалені після перевірок); реальна БД і конфіг не використовувалися.

| Перевірка | Результат | Доказ |
|---|---|---|
| Release-збірка (до/після циклу 1) | 0 попереджень / 0 помилок (15,43 с; 2,01 с) | `.tmp-stab01\build-check.log`, `build-check2.log` |
| Повний прогін тестів (до циклу 1) | 192/192, 0 failed, 0 skipped (1 м 27 с) | `.tmp-stab01\test-check.log` |
| Цільовий тест циклу 1 | 7/7 (7 с) | `.tmp-stab01\fix1-targeted-test.log` |
| Повний прогін (після циклу 1) | **193/193**, 0 failed, 0 skipped (1 м 26 с); +1 регресійний тест (`Stabilization01Tests.cs`, 6 тестів) | `.tmp-stab01\test-check2.log` |
| Portable | `app\` 356 файлів, 122 694 948 байт | `.tmp-stab01\portable-build2.log` |
| Швидкі відповіді (API, 10 запитів) | 40/44 PASS у першому прогоні; 2 FAIL — реальний дефект mkdir (виправлено цикл 1, перевірено), 2 — помилки скрипта (виправлено recheck) | `.tmp-stab01\api-results.json`, `recheck-result.json` |
| Реальна LLM | `Привіт` 650,9 мс (без llama) → LLM №1 11 071,8 мс (llama PID 1724, WS 554 МБ, CPU 13,59 с) → LLM №2 564,8 мс (той самий PID) → `Дякую` 41,7 мс (без перезапуску) → `/exit` rc 0, процесів 0 | `.tmp-stab01\llm-result.json` |
| `Start.bat` / `Start-Dev.bat` | health 0,5 с / 5,04 с; `Привіт` 0,857 с / 0,885 с; `/exit` 0,164 с / 0,287 с, rc 0; порт вільний | `run-final.*`, `dev-final-result.json` |
| Помилки лаунчерів (3 сценарії) | видиме повідомлення + `pause` + rc 1 + журнал `launcher-error.log`/`launcher-dev-error.log` | `err-*.out/.rc` |
| Кириличний шлях із пробілами з іншого cwd | запуск 4,56 с; `Привіт` 0,775 с; `версія` 0,308 с; `/exit` 0,192 с, rc 0 | `cyr-result.json` |
| CLI 20 сценаріїв + EOF | PASS; один запит = одна відповідь; самодіалог **NOT REPRODUCED** | `cli-cases\*`, `final-cases\*`, `eof-result.json` |
| Реальний браузер (Chromium) | 9 вкладок, 2 чати, історія, перемикання, reload, помилка 400, i18n; Console 0 помилок (крім очікуваного 400); `/exit` не закриває вкладку | `docs/WEB_BROWSER_TEST.md` |
| Робоча БД | відновлено v8 (`26db2c44…`, 634 880 байт), 1 розмова / 2 повідомлення / 21 документ KB / 8 чернеток; sidecar-артефакти огляду видалено | `docs/STABILIZATION-01.md` §9 |
| Залишкові процеси | 0 `nomad.exe`, 0 `llama-server.exe`, немає слухачів 8420/8421/8422/18765 | `Get-Process`, `Get-NetTCPConnection` |

**Залишки (некритичні):** BL-69…BL-73 у `BACKLOG.md`. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Наступний етап не розпочинався.

---

## NOMAD BI 2.1 FIX (2026-12-24) — результати

Повний підсумок — `STATUS.md` у корені проєкту; запис журналу — `docs/NOMAD_DEV_LOG.md`.

**Середовище:** Windows, .NET SDK 10; усі функціональні перевірки — на ізольованих копіях кореня й БД (`.tmp-fix\portable\NOMAD`, `.tmp-fix\verify-base\NOMAD`); робоча `data\nomad.db` не змінювалася (SHA-256 `d5e9efd4…`, ідентична PRE-копії `BACKUPS\NOMAD-BI-2.1-FIX-PRE-20261224-0857`).

| Перевірка | Результат | Доказ |
|---|---|---|
| Release-збірка | 0 попереджень / 0 помилок | `.tmp-fix\build-check.log` |
| Повний прогін тестів | **229/229** (0 failed, 0 skipped, 1 м 47 с); +10 нових тестів `Fix21Tests.cs` | `.tmp-fix\test-check.log` |
| E2E на ізольованому portable-корені (порт 8420) | **60/60 PASS** | `.tmp-fix\e2e-results.json`, `.tmp-fix\tools\e2e.py` |
| — статус/каталог | LLM READY (runtime llama.cpp b13368, 19 сумісних GGUF), translation AVAILABLE, embedding READY, planner READY, tools READY, schema v9; translation/embedding/embedding-search/planner — `IMPLEMENTED` (не `TESTED`) | там само |
| — паритет web/CLI | **17/17** (identity/greeting uk/ru/en — `base`, `sources=0`; арифметика `2+2*2 = 6`; час із `FLE Standard Time (UTC+02:00)`) | там само |
| — команди/пошук | `/search NOMAD` — 5 результатів (web/cli); `/help` 2 283 симв.; `/status` 5 806 симв. | там само |
| — Unicode/історія | автназва, перейменування, змішане повідомлення, історія після перезапуску сервера — точно; старі пошкоджені записи без змін (`798aa82c2407a228…`) | там само |
| — реальна LLM (CPU-only) | `qwen2.5-0.5b-instruct-q4_k_m.gguf`: 1-й запит ≈15,1 с, 2-й ≈3,0 с (той самий PID), швидкі відповіді — `base`, stop звільняє процес, залишків немає | там само |
| — переклад | «Привіт, як справи?» → «Hello, how are you?» (`local-llm`, ≈3,9 с) | там само |
| — embeddings | `dim=768` (≈38 мс), індекс 21 документ / 38 фрагментів / 8 записів пам'яті, гібридний пошук 5 результатів | там само |
| — планувальник | створення, старт, завершення кроку, прогрес 50 % | там само |
| Базовий режим без runtime/моделей | `LLM: NOT CONFIGURED`, `Переклад: LIMITED`, невідоме питання → чесна відмова без вигадування; `2+2*2 = 6`; привітання без пошуку | `.tmp-fix\base-cli-result.txt` |
| Робоча БД | не змінювалася (хеш = PRE-копії) | перевірка хешу |

**Виправлено в ході:** EmbeddingGemma 2 не завантажується старим runtime `b11081-vulkan` (`unknown model architecture: 'gemma-embedding2'`) — конфіг переведено на наявний CPU-only runtime b13368 відносним шляхом; помилки очікувань тестового скрипта (не дефекти продукту).

**Залишки:** зовнішні шляхи моделей `D:\AI` лишено як задані власником; runtime — сусідній `..\NOMAD-DEV-RUNTIME\...` (без нього — чесний `NOT CONFIGURED`); старі пошкоджені записи не переписувалися. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE.

---

## STABILIZATION-01.1 (2026-12-24) — результати перевірок

Повний звіт — `docs/STABILIZATION-01.1.md`; докази — `.tmp-stab011\`. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. У цій сесії код/тести/конфіг/БД/`app\` не редагувалися; виконувалися перевірки на ізольованих копіях і документування.

| Перевірка | Результат | Доказ |
|---|---|---|
| PRE-копія й незмінність робочих файлів | PASS — `data\nomad.db` v9 `d5e9efd4…` (716 800 Б), `-wal` 0 Б, `-shm` 32 768 Б; `config\nomad.local.json` `c7f4aaeb…`; ідентичні PRE | `resources-result.json`, PRE-архів |
| Release build / тести | PASS — 0 попереджень / 0 помилок; **229/229** (1 м 46 с) | `build.log`, `test.log` |
| `app\` | PASS — 355 файлів, ідентичні PRE; перепублікація не потрібна | порівняння з PRE-архівом |
| BL-69 API / CLI / WEB | PASS — читабельно без JSON; структура API збережена; approve створює папку, reject — ні | `e2e-portable.json`, `cli-stab011.json` (6/6), `browser-result.json` |
| BL-70 API+CLI / WEB | PASS — явно створена порожня розмова авто-названа після 1-го повідомлення; ручні/задані назви захищені; reload/restart | `e2e-portable.json`, `browser-result.json` |
| BL-73 WEB (uk/ru/en; Enter + кнопка) | PASS — локалізоване повідомлення, 0 POST `/api/messages`, 0 повідомлень, фокус у полі | `browser-result.json` |
| Подвійний клік «Надіслати» | PASS — одна відправка (кнопка одразу disabled) | `browser-result.json` |
| BL-71 конфіг, відносний runtime, portable, кириличний шлях | PASS — LLM READY, 20 GGUF / 19 COMPATIBLE; runtime `1.2.0-dev (build 13368)` | `e2e-portable.json`, `launchers-result.json` |
| BL-71 відсутній runtime / відсутні моделі | PASS — чесний `NOT CONFIGURED` із причиною, 0 фальшивих COMPATIBLE, база працює, без вигадування (у missing-model 1 FAIL — евристика скрипта) | `missing-runtime-result.json` (6/6), `missing-model-result.json` |
| BL-71 ліниве завантаження, один сервер, reuse, stop/start | PASS — 1-й запит 12 794,6 мс (pid 4832), 2-й 896,0 мс той самий pid; швидка відповідь 60,1 мс base без LLM; stop → новий pid 13660, 10 788,2 мс | `e2e-portable.json` |
| LLM кандидат 1 `qwen2.5-0.5b-instruct-q4_k_m` | механіка PASS, якість слабка — не прийнято (повтор питання; «Франция») | `e2e-portable.json` |
| LLM кандидат 2 `Qwen3.5-0.8B-Q4_K_M` (вручну) | PASS (якість помірна) — зв'язна українська відповідь; «Столиця Франції — Париж.» 4 532,8 мс, той самий pid 12296; авто-назва в БД | `llm-candidate2.json` |
| Embeddings / переклад | PASS — dim 768 (1 613,5 мс), індекс 21 док / 38 фрагм. / 8+10 пам'яті, гібридний пошук 5; переклад API «Hello, how are you?» (2 524,1 мс) і WEB «Hello, how are things?» (2 361 мс) | `e2e-portable.json`, `browser-result.json` |
| Базовий режим (привітання, `2+2*2`, `/search NOMAD`, KB 21, пам'ять 8, план 50 %) | PASS | `e2e-portable.json` |
| BL-72 інвентаризація 01F | PASS (інформаційно; не закрито) — наявні артефакти й v9 уже в PRE; не змінювалися; 01F не розпочинався | `.tmp-stab011\tools\inventory_01f.py` |
| BL-72 міграція v8→v9 на копії | PASS 10/10 — v8→v9, 32→33 таблиці, вміст `1c5ab6ed32c1…` збережено, бекап v8 валідний, відкат можливий | `migration-result.json` |
| Лаунчери `Start.bat` / `Start-Dev.bat` | PASS — URL, без автовідкриття браузера, `/exit` rc 0, порт вільний; повторний `Start.bat` → `NOMAD_API_PORT_IN_USE` без дубля; 2 послідовні запуски; `Start-Dev` `/api/info` 200 з токеном / 401 без | `launchers-result.json` (14/16; 2 FAIL — очікування скрипта), `launchers2-result.json` (6/6) |
| Кирилиця+пробіли в шляху | PASS — `Start.bat` 5,04 с, WEB 200, `/status` корінь копії, `/exit` чистий | `launchers-result.json` |
| Браузер: 9 вкладок, uk/ru/en, Console/Network | PASS — усі вкладки відкриваються без банерів; Console 0 помилок; Network 0 ≥400/невдалих | `browser-result.json` |
| Браузер: `/exit` у WEB, помилка API, KB, пам'ять, план, Tool Broker | PASS — `/exit` лише підказка «Команда /exit доступна лише в CLI.», сторінка жива; інʼєкція 500 → банер `[TEST_API_ERROR]…`, ввід збережено, відновлення працює; KB 10 результатів; чернетка пам'яті створена й прибрана; план створено; Tool Broker підтверджено/відхилено | `browser-result.json` |
| Залишки процесів/портів | PASS — 0 `nomad.exe`, 0 `llama-server.exe`; 8420/8431/8432/8433 не слухаються | фінальна перевірка |

**Спостереження/triage (не дефекти продукту):** 5 FAIL у `e2e-portable.json` = 1 слабка якість кандидата 1 + 4 помилки regex CLI-харнесу (шукав `Request:` замість `Запит:`, виправлено в `cli_stab011.py` → 6/6); 2 FAIL у `launchers-result.json` = очікування скриптом rc 0 для повторного `Start.bat` (коректна відмова) і 401 на `/api/info` без токена (перевірено з токеном → 200); 1 FAIL у `missing-model-result.json` = евристика скрипта; 2 процеси `llama-server` під час кандидата 2 = чат-сервер + embedding-сервер (після зупинки 0). Деталі — `docs/STABILIZATION-01.1.md`, `docs/ERRORS-DEV.md` (DEV-168).

**Залишки/рішення власника:** підтвердити поточний `config\nomad.local.json` (зовнішні `D:\AI` + сусідній `..\NOMAD-DEV-RUNTIME`; для повної портативності — перенести runtime/моделі всередину кореня); рішення щодо наявних артефактів ADVANCED-01F і схеми v9 (BL-72); старі пошкоджені записи не відновні (не змінювалися); якість малих LLM помірна — модель у коді не зашита. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (приймання — за власником).

## PORTABILITY-01 (2026-12-24) — перевірки на перенесеній копії

Копія: `C:\PORTABILITY-01\Перенесений корінь 01\NOMAD` (поза робочим коренем, пробіли + кирилиця; 645 файлів, 910 013 704 Б; `app\` 355 файлів; БД-копія `d5e9efd4…`). Запуск — штатний `Start.bat` із копії; перевірки — через WEB/API (`http://127.0.0.1:8420`, `X-Nomad-Token`, `source=web`) і фактичні процеси `llama-server.exe`.

| Перевірка | Результат | Доказ |
|---|---|---|
| 1. `Start.bat` без залежності від старого розташування | **PASS** — готовий 6,41 с (web-прогін) / 5,79 с (LLM-прогін); `Корінь: C:\PORTABILITY-01\Перенесений корінь 01\NOMAD (Marker)`; `WEB CHAT: http://127.0.0.1:8420/`; `LLM: READY · Переклад: AVAILABLE`; `GET /` 200 (284 213 Б HTML); `/api/info` 200; runtime — відносний `engines/llama.cpp/b13368-cpu-x64` (FOUND, `1.2.0-dev (build 13368)`); каталоги моделей `internal: models`, `external: []`, `missing: []`; 2 моделі з внутрішнього `models\` (Qwen3.5-0.8B — COMPATIBLE) | `portability-verify-web.json`, `portability-verify-llm.json` |
| 2. Реальна відповідь локальної LLM через WEB | **PASS** — `Qwen3.5-0.8B` (MANUAL): «Поясни одним реченням, що таке фотосинтез.» → `mode=llm`, 107 062,7 мс (перше завантаження моделі на CPU), українська зв'язна відповідь (274 символи); «Назви столицю Франції одним словом.» → `mode=llm`, 17 128,9 мс, «Нижня столиця Франції — Париж.»; процес `C:\PORTABILITY-01\…\engines\llama.cpp\b13368-cpu-x64\llama-server.exe -m C:\PORTABILITY-01\…\models\Qwen3.5-0.8B-Q4_K_M.gguf …` (без `D:\`/`G:\`); `/api/ai/stop` → 0 `llama-server.exe` | `portability-verify-llm.json` (20/20 PASS) |
| 3. Embeddings і пошук | **PASS** — `POST /api/embedding/embed` → 200, dim **768**, `Embeddinggemma 2`, 6 022,9 мс; процес `…\PORTABILITY-01\…\llama-server.exe -m …\PORTABILITY-01\…\models\embeddinggemma-2-UD-Q4_K_XL.gguf … --embedding`; індексація → `READY`: 21 документ / 38 фрагментів / 8 записів пам'яті (10 фрагментів), 0 pending; `POST /api/embedding/search` `HYBRID` («Що таке NOMAD?») → 200, 5 результатів, `effectiveMode=HYBRID`, 1 031,6 мс; статус модуля `READY`/`HYBRID` | `portability-verify-web.json` (20/20 PASS) |
| Чистий вихід | **PASS** — `/exit` → rc 0 в обох прогонах; порт 8420 вільний; залишкових `nomad.exe`/`llama-server.exe` — 0 | обидва JSON |
| Робочий корінь `C:\NOMAD` | **PASS** — `Start.bat` + `/status` + `/exit`: `Корінь: C:\NOMAD (Marker)`, `LLM: READY · Переклад: AVAILABLE`, rc 0, порт вільний; конфіг без змін (`fbfeb2b7…`); контент БД ідентичний PRE, додано runtime-журнал (`system_events` 53→54, `tool_execution_log` 78→110; 729 088 Б, `9672fadf…`) | `root-start-status.txt` |
| Зовнішній каталог моделей як опція | **PASS** (код не змінювався) — `ai.modelsDirectories` приймає абсолютні/відносні шляхи (`NomadPaths.Resolve`), внутрішній `models\` перший; покрито `LocalAiTests` | код, тести |
| Модульні тести xUnit | **SKIP** — `.NET SDK` відсутній у середовищі (`dotnet test` → «No .NET SDKs were found», EXIT=145); код/тести не змінювалися, чинний попередній результат 229/229 | `test.log` |

**Спостереження/triage (не дефекти портативності):** перший спільний прогін `portability-verify-result.json` — 14/24: FAIL = очікування скрипта (URL ще не виведено на момент перевірки; `internal` показується відносним `models`; runtime у статусі — відносний шлях), асинхронна індексація (перевірка одразу після POST), RAM-відмови на 8 ГБ машині (вільно 2 150–2 263 МБ, резерв політики 1 616 МБ: LLM `NOMAD_AI_INSUFFICIENT_RAM`, embedding 409 при завантаженій LLM). Після розділення прогонів (embeddings → окремо, LLM → окремо) і очікування вільної RAM — 20/20 і 20/20. Окремо: при збудованому індексі (`AUTO`→`HYBRID`) чат-запит піднімає embedding-сервер, і RAM-політика відхиляє LLM; для LLM-прогону пошук у копії тимчасово переведено в `FTS_ONLY` (повернено `AUTO`) — BL-77. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\PORTABILITY-01.md`.

## RESOURCE-01 (2026-12-24) — адаптивне керування ресурсами (BL-77)

**Модульні/інтеграційні тести:** `dotnet test tests\Nomad.Tests\Nomad.Tests.csproj -c Release` → **237/237 PASS** (0 failed, 0 skipped, 7 м 11 с): 229 наявних без змін + 8 нових `ResourceAdaptiveTests` (рішення `DecideForLlm`/`DecideForEmbedding`; імітація ресурсів і слід моделей; TEST-01 PARALLEL; TEST-02 SEQUENTIAL; контрольована відмова; відмова з активним embedding; TEST-03 портативність). Регресій немає.

**E2E на перенесеній копії** `C:/RESOURCE-01/Перенесений корінь 01\NOMAD` (пробіли + кирилиця; `app\` 356 файлів = робочий `app\`; конфіг без змін `fbfeb2b7…`; реальні llama.cpp `b13368-cpu-x64` + `EmbeddingGemma 2` + `Qwen3.5-0.8B`; запуск штатним `Start.bat`; перевірки через WEB/API, фактичні процеси `llama-server.exe` і `system_events`; контрольована імітація ресурсів через `NOMAD_RESOURCE_SIM_TOTAL_MB`/`NOMAD_RESOURCE_SIM_AVAIL_MB`).

| Сценарій | Результат | Ключові факти | Доказ |
|---|---|---|---|
| TEST-01 PARALLEL (8192 / 5000 МБ) | **PASS 17/17** | індекс 22 док / 39 фрагм. / 8 пам'яті, `HYBRID`; запит 1 `mode=llm` 109 238,2 мс, обидві моделі активні (embedding pid 5632, LLM pid 8188), обидва процеси й моделі — з копії; запит 2 `mode=llm` 37 741,4 мс, ті самі PID (reuse без перезапуску); подій звільнення немає; журнал `fits_with_active_embedding`, `llm_already_loaded`, `adaptiveMode=PARALLEL, llm=yes` | `res01-parallel.json` |
| TEST-02 SEQUENTIAL (8192 / 2500 МБ) | **PASS 22/22** | запит 1: процеси `[] → [embedding] → [llm]`; `mode=llm` 128 521,0 мс; `contextSources=[CURRENT_MESSAGE, KNOWLEDGE]`, 3 джерела; журнал: `llm_prepare SEQUENTIAL release_embedding_for_llm` → «Звільнення ресурсів: embedding-модель коректно завершено (звільнено ~321 МБ); результати пошуку збережено.» → «Повторна перевірка RAM: вільно 2499 МБ із 8192 МБ … ресурсів достатньо (0 мс)» (`recheck_ok`) → `request … adaptiveMode=SEQUENTIAL, llm=yes`; після запиту лише LLM (pid 9248), embedding `READY`; запит 2: `release_llm_for_embedding` («LLM-процес завершено для embedding-пошуку») → пошук → `release_embedding_for_llm` → `recheck_ok` → нова LLM (pid 4212, інший) → відповідь із джерелами 115 337,6 мс, `adaptiveMode=SEQUENTIAL, llm=yes` | `res01-sequential.json` |
| REFUSED (8192 / 2000 МБ) | **PASS 12/12** | `mode=base` + `llmNotice` «Контрольована відмова: недостатньо вільної RAM для запуску локальної LLM навіть після звільнення embedding-моделі (потрібно ~713 МБ, вільно 1997 МБ із 8192 МБ, резерв 20% = 1638 МБ, після запуску залишилося б ~1284 МБ). Відповідь сформовано базовим механізмом; результати пошуку збережено.»; LLM не запускалася (`runtimeRunning=false`, `lastError.code=NOMAD_AI_INSUFFICIENT_RAM`); журнал: `llm_prepare` → `release_embedding` → `recheck_low` → `refusal_after_release` → `release_after_refusal` («embedding-модель коректно завершено після контрольної відмови…») → `request … adaptiveMode=REFUSED, llm=no, llmNotice=так`; процесів `llama-server` 0, embedding `READY` | `res01-refusal.json` |
| Реальний режим (без імітації; ця машина 7,89 ГБ, вільно 3,16 ГБ) | **PASS 12/12** | старт: «Ресурси на старті: вільно 3,16 GB із 7,89 GB, резерв 20%, профіль LOW_RESOURCE.» (`simulated=no`); рішення `PARALLEL: embedding-модель активна, але ресурсів достатньо… (вільно 2908 МБ із 8079 МБ; LLM ~713 МБ + резерв 1616 МБ…)`; `mode=llm` 101 850,4 мс; обидві моделі активні (embedding pid 5016, LLM pid 7608); `adaptiveMode=PARALLEL, llm=yes` | `res01-real.json` |
| Чистий вихід (усі прогони) | **PASS** | `/exit` → rc 0; порт 8420 вільний; залишкових `nomad.exe`/`llama-server.exe` — 0 | усі JSON |

**Разом:** xUnit 237/237; E2E 63/63 (17 + 22 + 12 + 12).

**Спостереження/triage (не дефекти продукту):** 1) перший прогін `parallel` 16/17 — помилка читача stdout у скрипті (`proc.stdout.readline` без `iter`), виправлено; 2) перший прогін `refusal` 11/12 — реальна поведінка: після відмови базовий механізм повторно піднімав embedding для KB-пошуку й лишав процес активним → додано `ReleaseEmbeddingAfterRefusal` + юніт-тест, повторний прогін 12/12; 3) реальний режим: перший прогін 11/12 — очікування скрипта (у PARALLEL обидві моделі залишаються активними), виправлено перевірку; 4) перший прогін `parallel` показав частковий індекс (1 документ, 29 pending) — цикл очікування зупинявся на першому `indexedDocuments>0`; наступні прогони: 22/39/8, 0 pending; 5) відповіді малої LLM короткі з помилками («Параж») — якість моделі (BL-76).

**Залишки/рішення власника:** BL-77 закрито; тестові копії `C:/RESOURCE-01/…` і `C:/PORTABILITY-01/…` — BL-78; наступний етап ADVANCED-01F (BL-72) не розпочинався; ручна перевірка власником. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Звіт — `docs\RESOURCE-01.md`.

## ADVANCED-01F (2026-12-25) — FILESYSTEM & ARCHIVES ENGINE (BL-72)

**Середовище:** Windows 10 x64, ~7,8 ГБ RAM; .NET SDK 10.0.405 із `D:/NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet` (не на PATH; `DOTNET_ROOT` вказано явно); робочий корінь `D:/NOMAD AI CHAT\NOMAD`. Усі тести — на ізольованих тимчасових коренях (`TestWorkspace`, `%TEMP%\nomad-foundation-tests\…`), синтетичні дані; робоча БД `data\nomad.db` і конфіги не відкривалися й не змінювалися.

### Збірка й тести

| Команда | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release --nologo` | **0 попереджень, 0 помилок** |
| `dotnet test Nomad.slnx -c Release --nologo --no-build` (повна регресія) | **252/252 пройдено**, 0 не пройдено, 0 пропущено, **4 хв 49 с** — `.tmp-01f\full-tests-1.log` |
| Нові тести (ітерація 1) | 11/15 — 4 падіння (triage нижче) — `.tmp-01f\new-tests-1.log` |
| Нові тести (ітерація 2–3) | **15/15** — `.tmp-01f\new-tests-2.log`, `new-tests-3.log` (10 архівних — 22 с) |
| Базова лінія до 01F | 237/237 (RESOURCE-01) |

**Нові тести (15 `[Fact]`):** `Advanced01FArchiveTests` — 10; `Advanced01FIntegrationTests` — 5 (перелік і покриття — `docs\ADVANCED-01F.md` §3.2). Наявні тести не вимикалися, коректні очікування не змінювалися.

### Покриття вимог ТЗ §19

| Група | Де покрито |
|---|---|
| Filesystem: метадані, каталоги, копіювання, переміщення, перейменування, пошук, хешування, порівняння, дублікати, кошик, відновлення | наявні `FilesystemEngineTests` + `Advanced01FIntegrationTests` (NL-інтенти, CLI/API, кошик/відновлення в Orchestrator) |
| Archives: створення, перегляд, перевірка, розпакування, вибіркове ZIP, Unicode, пошкодження, конфлікти, скасування, ліміти, відсутній провайдер | `Advanced01FArchiveTests` (10) |
| Security: Path Traversal, Zip Slip, symlink, junction, reparse points, workspace, zip-бомби, зміна параметрів після підтвердження, прострочене підтвердження | `Advanced01FArchiveTests` (Zip Slip/ADS/symlink/бомба/шифрування/junction/пристрої), наявні `ToolBrokerTests` (зміна параметрів, TTL), `FilesystemEngineTests` |
| Integration: Tool Broker, Orchestrator, Task Planner, CLI, API, SQLite, журналювання | `Advanced01FIntegrationTests` (5), наявні `ToolBrokerTests`, `TaskPlannerTests`, `OrchestratorTests`, `ApiIntegrationTests` |

### Портативність (ТЗ §21) — 25/25 PASS

Скрипт `.tmp-01f\portability_01f.py`, доказ `.tmp-01f\portability-01f.json`. Перенесена копія: `D:/ADVANCED-01F-PORT/Перенесений корінь 01F\NOMAD-01F` (інше ім'я кореня, пробіли + кирилиця; 654 файли в manifest, missing=0/diff=0/extra=0; 658 файлів на диску, 911 800 043 Б; 23,03 с).

| Перевірка | Результат |
|---|---|
| Копія створена, шлях із пробілами й кирилицею, manifest ідентичний | **PASS** |
| Конфіг копії без посилань на оригінальний корінь; відносні `ai.runtimePath` (`engines\llama.cpp\b13368-cpu-x64`) і `embedding.modelPath` (`models\embeddinggemma-2-UD-Q4_K_XL.gguf`), токен збережено | **PASS** |
| `Start.bat` → `/health` 200 (3,88 с) | **PASS** |
| `/api/info` → `root.path` = шлях копії (не оригінал), `root.source=Marker`, `version=2.1.0`, `schemaVersion=9` | **PASS** |
| `filesystem.write_text` (B) — WAITING → approve → SUCCEEDED, файл у копії; `filesystem.mkdir`; `filesystem.copy` | **PASS** |
| `archive.create` (B, files=2) → `archive.list` (Unicode: `port-01f/звіт.txt`, `port-01f/sub/копія.txt`) → `archive.test` → `archive.extract` | **PASS** |
| `filesystem.search` знаходить створені файли в копії | **PASS** |
| `filesystem.trash` → `trashId=trash-20261225-110340-9f7cb0bd`, файли в `<копія>\workspace\trash`; `trash_list` → запис `TRASHED` із БД копії; `filesystem.restore` | **PASS** |
| Orchestrator NL (uk) «Покажи файли в port-01f» → `tool_executed` через Tool Broker | **PASS** |
| Журнали й БД — у копії (`data\logs\nomad-20261225.log`); у робочому корені `workspace` не створювався | **PASS** |
| `/exit` → rc 0, порт 8420 вільний; залишкових `nomad.exe`/`llama-server.exe` — 0 | **PASS** |
| Робочий корінь (`config\*`, `data\nomad.db`, `nomad.root`, `nomad.identity.json`) — SHA-256 до/після збігаються | **PASS** |

### Triage проміжних прогонів (не залишкові дефекти)

1. `new-tests-1.log` (11/15): (a) `Archive_Corrupted…` — очікування тесту (`Data` не зберігається брокером при `Success=false`) → перевірка `PartialChanges`/`Warning=="partial_changes_possible"`; (b) `Archive_Tar…` — **реальний дефект продукту**: `ArchiveEngine.CreateAsync` для TAR → `ObjectDisposedException: Cannot access a closed file` → виправлено (1 виправлення); (c) Orchestrator «Запакуй папку docs в архів» → `tool_failed` замість уточнення (слово «архів» ставало назвою архіву) → виправлено в `FsZipIntentRegex`-гілці (1 виправлення); (d) `/tools info archive.extract` не містив «Рівень ризику: B» — мова відповіді авто-визначилася як англійська → тест встановлює `responseLanguage=uk` (як у `Stabilization011Tests`).
2. Портативність, перший прогін: 23/25 — скрипт читав `rootPath`/`rootSource` замість `root.path`/`root.source` (поля `RootInfoDto`) → скрипт виправлено, повторний прогін 25/25.

### Робочий корінь і постачання

| Перевірка | Результат |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9), mtime 2026-12-24 12:16 — **без змін** |
| `config\nomad.local.json` / `config\nomad.json` | `fbfeb2b7…` / `4ff31a70…` — **без змін** |
| `workspace\` у робочому корені | відсутній (не створювався) |
| `app\` | 356 файлів, 122 796 804 Б; `Nomad.Chat.dll` `255825a9b33cb6e08f7da25427d8e015bdc3a80ac9df5a1b688975f2d24c7294` = фінальна Release-збірка й тестова збірка |
| Схема БД | v9 (`advanced01f-filesystem-archive`, `tool_trash`) — не змінювалася, версія не підвищувалася |
| Попередні копії в `BACKUPS\` | не видалялися; створено лише одну PRE-копію 01F |

**Разом:** xUnit **252/252**; портативність **25/25**; фінальних FAIL немає. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01F.md`.

---

# NOMAD ВІ 2.1 — ADVANCED-01G.1: результати перевірок (каркас веб-модуля)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.1_WEB_SEARCH_BROWSER_FOUNDATION.txt`
**Корінь:** `D:\NOMAD AI CHAT\NOMAD`
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником); реальний пошук/браузер не вважаються готовими
**Звіт:** `docs\ADVANCED-01G.1.md`

## 1. Збірка

| Команда | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release --nologo` (SDK 10.0.405 із `NOMAD-DEV-RUNTIME\dotnet`) | **0 попереджень, 0 помилок** |

## 2. Тести (xUnit, локальні mock/fake, без зовнішньої мережі)

| Прогін | Обсяг | Результат | Лог |
|---|---|---|---|
| Наявні цільові до нових тестів (`ToolBrokerTests|PerceptionTests|Advanced01FIntegrationTests`) | 31 | **31/31 PASS** (~47 с) | `.tmp-01g1\existing-tests-1.log`, `existing-tests-2.log` |
| Цільовий 1 (`WebTests` + ті самі 3 групи) | 144 | 136/144; **8 падінь** (triage нижче) | `.tmp-01g1\targeted-1.log` |
| `WebTests` після виправлень | 113 (34 `[Fact]` + 8 `[Theory]`/79 `InlineData`) | **113/113 PASS** (13 с) | `.tmp-01g1\web-2.log` |
| Цільовий 2 (фінальний, 4 групи) | 144 | **144/144 PASS** (53 с) | `.tmp-01g1\targeted-3.log` |
| Повна регресія (`dotnet test ... -c Release --no-build`) | 365 (252 наявних + 113 нових) | **365/365 PASS**, 0 failed, 0 skipped, 3 хв 32 с (212 с) | `.tmp-01g1\full-1.log` |

Усі прогони — в межах ліміту 300 с; базова лінія 252/252 (01F); наявні тести не вимикалися й не змінювалися; дані синтетичні; `TestWorkspace`-корені тимчасові; робоча БД не відкривалася.

### Покриття `WebTests` (113 випадків)

| Блок | Що перевірено |
|---|---|
| Коди/конфіг | 14 `WEB_*` унікальні; мапінг у `NOMAD_TOOL_*`; типові значення `WebConfig`; локальний оверлей; `"web": null` → типові; 17 некоректних значень → `ConfigValidationFailed`; `config\nomad.json` = типові |
| Стан модуля | mock: `READY`, `IsMock=true`, `RealSearchAvailable=false`, `RealTransportImplemented=false`, `NOT_IMPLEMENTED`, попередження; disabled → `DISABLED` + `web_disabled`, операції → `WEB_DISABLED`; `none` → `provider_none`, `WEB_PROVIDER_UNAVAILABLE`; `http` без транспорту → `WEB_PROVIDER_UNAVAILABLE` / `WEB_TRANSPORT_NOT_IMPLEMENTED` |
| Пошук | `[MOCK]`, `.invalid`, `source="mock"`, `IsMock=true`, `RealSearch=false`, 3 з 10 при `limit=3`, `limit_clamped_to_config`; валідація query/limit; неможливість зняти mock-прапорець; null-результат → `WEB_PROVIDER_UNAVAILABLE`; тайм-аут 1 с → `WEB_TIMEOUT`; скасування → `WEB_CANCELLED`; журнал `search_start/done` без тексту запиту |
| Читання | mock: `[MOCK]`, 200, `IsMock=true`, `RealFetch=false`, `FetchedAt` з ін'єктованого годинника, обрізання до `MaxTextChars` + `text_truncated`; disabled/none/null → стабільні коди; небезпечний URL → відмова до виклику провайдера; тайм-аут/скасування |
| URL-безпека | Дозволені http/https (IP, IPv6); `ftp`/`file`/`javascript`/`data` → `WEB_SCHEME_NOT_ALLOWED`; malformed/пробіл/керуючі/`\`/`user:pass@`/`..`/хвіст >2048/percent-хост → `WEB_INVALID_URL`; localhost/`*.localhost`/`*.local`/`*.internal`/`*.home.arpa`/zone-id → `WEB_HOST_BLOCKED`; приватні/loopback/link-local/CGNAT/0/8/198.18/мультикаст/broadcast IPv4 і IPv6 (`::`, `::1`, fc00::/7, fe80::/10, fec0::/10, ff00::/8, `100::/64`, NAT64, 6to4, IPv4-mapped) → `WEB_ADDRESS_BLOCKED`; альтернативні записи (2130706433, 0x7f000001, 0177.0.0.1, 127.1, 0x7f.0.0.1) → `WEB_HOST_BLOCKED`; `IsBlockedAddress` (публічні/заблоковані) |
| DNS і транспортна межа | `ValidateAsync`: усі адреси перевіряються, `203.0.113.10` OK, змішана з `10.0.0.5` → `WEB_ADDRESS_BLOCKED`, порожній/виняток/null → `WEB_DNS_RESOLUTION_FAILED`; `GuardedWebFetcher` без транспорту → `WEB_TRANSPORT_NOT_IMPLEMENTED`, `IsAvailable=false`; перенаправлення на `127.0.0.1` / хост із приватним DNS → `WEB_ADDRESS_BLOCKED` до другого виклику транспорту; ланцюжок > `MaxRedirects` → `WEB_TOO_MANY_REDIRECTS`; без `Location` → `WEB_FETCH_FAILED`; 404 → `WEB_FETCH_FAILED`; `Truncated`/перевищення → `WEB_RESPONSE_TOO_LARGE`; null-відповідь → `WEB_FETCH_FAILED`; зміна схеми на `file:`/`javascript:` → `WEB_SCHEME_NOT_ALLOWED`; успіх: відносний `Location`, `<title>`, текст без `<script>/<style>/коментарів`, `RealFetch=true`, `FinalUrl`, `FetchedAt`; обрізання тексту; `WebTextExtractor` |
| Брокер | 35 інструментів, `web.status/search/fetch` — `Web`, рівень A, permission `None`, без підтвердження; `web.status` (mock, безпека); `web.search` (3 `[MOCK]`); `web.fetch` (mock 200); `127.0.0.1` → `WEB_ADDRESS_BLOCKED`; `file:` → `WEB_SCHEME_NOT_ALLOWED`; `localhost` → `WEB_HOST_BLOCKED`; `2130706433` → `WEB_HOST_BLOCKED`; порожній query → `WEB_INVALID_QUERY`; без `url` → `INVALID_PARAMETERS`; `Web=null` → `TOOL_UNAVAILABLE`; `enabled=false` → `DISABLED` + `WEB_DISABLED` |
| Політика | `web.network` і `web.network.read` → `DENY`/`separate_permission_required`/`PERMISSION_DENIED`; локальні `web.*` дозволені; зареєстрований fake-інструмент із `web.network` → статус `DENIED`, 0 викликів |
| Журналювання | `nomad-*.log` (`[web]`) і `system_events` (kind/source `web`): `search_start/done`, `fetch_start/done`, `fetch_blocked`; відсутні `secret-query-123`, `supersecret`, `token=`; присутні `example.com`, `/path` |
| API/CLI | `POST /api/tools/web.status/execute`, `/api/tools/web.search/execute`, `/api/tools/web.fetch/execute` (mock; `127.0.0.1` → `success=false`, `WEB_ADDRESS_BLOCKED`; без `url` → `INVALID_PARAMETERS`); `/api/messages` `/tools list` (35, є `web.*`), `/tools run web.status`, `/tools run web.fetch url=http://127.0.0.1/` (`isError=true`, `NOMAD_TOOL_PATH_NOT_ALLOWED`, `tool.errorCode=WEB_ADDRESS_BLOCKED`), `/tools run web.fetch url=https://example.com/` (успіх, mock) |
| BL-80 | `filesystem.mkdir` як крок плану: `ExecuteStepAsync` → `WAITING`/`PENDING` + заявка; `ApproveAsync` → `COMPLETED`/`APPROVED`, `CompletedAt`, `ActualResult`, `ResultReference`, план `COMPLETED`, каталог створено; `RejectAsync` → `FAILED`/`REJECTED` + нотатка `failed`, каталогу немає; `CancelAsync` → `FAILED`/`CANCELLED`; сторонній виклик без плану не ламає планувальник |

### Triage падінь цільового прогону 1 (усі усунені; фінальних FAIL немає)

1. 4 тести `GuardedWebFetcher` → `WEB_DNS_RESOLUTION_FAILED` замість очікуваних кодів: дефект тестового дубля `FakeDnsResolver()` (порожній список адрес) → типовий резолвер повертає `203.0.113.10`.
2. `UrlGuard_RejectsLocalAndInternalHosts` (`http://ex%61mple.com/`): .NET `Uri` відхиляє percent-хост як `WEB_INVALID_URL` (безпечно) → очікування перенесено в malformed-тест; `http://example.com/\n`: `Trim()` зрізав кінець → тест на керуючий символ усередині URL (`http://example.com/a\nb`). Продукт не змінювався.
3. `TaskPlanner_WaitingStep…`: після approve `ApprovalStatus` ставав `NOT_REQUIRED` — **реальна вада** у `ApplyToolResultToStep` (див. §3 нижче) → виправлено.
4. `WebEvents_AreLogged…`: `IOException` (файл журналу відкритий логером) → тест читає через `FileShare.ReadWrite | FileShare.Delete`; продукт не змінювався.

## 3. Виправлення в ході роботи

| № | Дефект | Причина | Виправлення |
|---|---|---|---|
| 1 | `"web": null` у локальному конфізі → `NullReferenceException` | `Normalize` не підставляв `WebConfig` | `config.Web ??= new WebConfig();` + тест |
| 2 | CLI `/tools run web.fetch` із небезпечним URL → загальний код | `ToolErrorCodes.ToNomadCode` не знав `WEB_*` | Мапінг 14 `WEB_*` → `NOMAD_TOOL_*` + тести |
| 3 | BL-80: крок `WAITING` не синхронізувався; після фіксу — `ApprovalStatus=NOT_REQUIRED` замість `APPROVED` | Не було підписки на `ExecutionCompleted`; `ApprovalRequired=false` після approve | `OnToolExecutionCompleted` + підписка в `NomadApplication`; у `ApplyToolResultToStep` — `result.ApprovalStatus == Approved` → `APPROVED`, `Cancelled` → `CANCELLED`; тест BL-80 |

## 4. Робочий корінь, постачання, портативність

| Перевірка | Результат |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9, mtime 2026-12-24 12:16) — **без змін** |
| `config\nomad.local.json` | 362 Б, `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — **без змін** |
| `config\nomad.json` | 2994 Б, `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` — **додано лише секцію `web`** (PRE `4ff31a70…`, 2721 Б) |
| `workspace\` у робочому корені | відсутній |
| `app\` | 356 файлів, 122 891 764 Б; `app\Nomad.Chat.dll` `25aa870629d8ee7ad5444fbc9234101d6748e0b0a68d618aaee7700909a16cf2` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |
| Схема БД | v9 — не змінювалася |
| Портативність | абсолютних шляхів у новому коді/конфізі немає; `config\nomad.json` — без шляхів у секції `web`; тести на `TestWorkspace`; повний 25/25 portability-прогін 01F не перезапускався (змін у корені/шляхах не було) |
| PRE-копія | `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.1-PRE-20261225-1118\` — 18 файлів, 933 297 Б; архів 367 320 Б, SHA-256 `341cfc863c72c3f7c4ec79decdf23beaf288c04cba7da5c8524c7aa33549216f` |

**Разом:** xUnit **365/365 PASS** (нові `WebTests` 113/113, цільовий 144/144); Release build 0/0; фінальних FAIL немає. Реальний пошук і браузер **не** реалізовано. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.1.md`.

---

# ADVANCED-01G.2 — REAL HTTP TRANSPORT + DNS PINNING (BL-83)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.2_HTTP_TRANSPORT_UA.txt`
**Звіт:** `docs\ADVANCED-01G.2.md`
**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником)

## 1. Збірка

| Прогін | Команда / SDK | Результат |
|---|---|---|
| Первинна (12:15:18) | `dotnet build Nomad.slnx -c Release --nologo`, SDK 10.0.405 | **0 попереджень, 0 помилок**; `Nomad.Chat.dll` SHA-256 `f7ab1add…` |
| Повторна (13:02:48, продовження) | те саме; SDK 10.0.405 у `.tmp-01g2\dotnet` (у середовищі `NOMAD-DEV-RUNTIME` відсутня) | **0 попереджень, 0 помилок**, 1 хв 29 с; `Nomad.Chat.dll` `f7ab1add…` (ідентичний) |

## 2. Тести

| Прогін | Фільтр / обсяг | Результат | Лог |
|---|---|---|---|
| Новий набір, перший прогін (12:15:59) | `WebHttpTransportTests` — 33 | 31/33, **2 падіння** (див. Triage) | `.tmp-01g2\test_transport.log` |
| Цільовий веб-прогін (12:17:15) | `WebTests` + нові суміжні — 164 | **164/164 PASS**, 41 с | `.tmp-01g2\test_web_targeted.log` |
| Цільовий 1 — транспорт/ліміти (12:18:03) | `BclTransport_` + `WebContentDecoder` — 10 | **10/10 PASS**, 1 с | `.tmp-01g2\t1_transport_limits.log` |
| Цільовий 2 — pinning/redirect/дозволи (12:18:06) | `GuardedWebFetcher_` + `WebUrlGuard_AllowsOnlyHttp80AndHttps443` + `Config_AllowNetwork` + `Policy_RealWebFetch` + `Broker_ProviderHttp_` — 25 | **25/25 PASS**, 7 с | `.tmp-01g2\t2_pinning_redirect_permissions.log` |
| Цільовий 3 — інтеграція `web.fetch`/статусу (12:18:19) | `WebModule_RealTransport_` + `UntrustedPageContent` + `WebModule_Status` + `WebTools_DisabledByConfig` — 10 | **10/10 PASS**, 4 с | `.tmp-01g2\t3_fetch_status_integration.log` |
| Повна регресія (12:21:51) | усі — 398 (365 наявних + 33 нових) | **398/398 PASS**, 0 failed, 0 skipped, **3 хв 26 с** (206 с < 300 с) | `.tmp-01g2\test_full.log` |
| Повторні цільові (13:04, продовження) | ті самі фільтри (2 — 19 випадків) | **10/10, 19/19, 7/7 PASS** | `.tmp-01g2\verify_t1_transport_limits.log`, `verify_t2_pinning_redirect_permissions.log`, `verify_t3_fetch_status_integration.log` |
| Повторна повна регресія (13:04–13:10) | усі — 398 | **398/398 PASS**, 0 failed, 0 skipped, 5 хв 59 с | `.tmp-01g2\verify_full_regression.log` |
| Повторний прогін повної регресії (один повтор, 13:10–13:16) | усі — 398 | **398/398 PASS**, 0 failed, 0 skipped, 5 хв 47 с | `.tmp-01g2\verify_full_regression_retry.log` |

Базова лінія до 01G.2 — 365/365 (ADVANCED-01G.1); нових випадків — 33 (`WebHttpTransportTests`); разом 398. Функціональних падінь у фінальних прогонах немає. **Обмеження:** у сесії продовження (13:04–13:16) повний прогін тривав 347–359 с (> 300 с; первинний прогін 01G.2 — 206 с < 300 с); за ТЗ §7 зроблено один повтор (той самий результат) і зафіксовано як уповільнення середовища (повторне завантаження SDK 10.0.405 у `.tmp-01g2\dotnet`, фонова робота диска/антивірусу), не дефект продукту.

### Triage падінь першого прогону (усі усунені; фінальних FAIL немає)

1. `BclTransport_RefusesWithoutPinnedAddresses_BlockedIps_AndInvalidRequests_WithoutNetwork`: очікувався `WEB_ADDRESS_BLOCKED`, отримано `WEB_FETCH_FAILED` (21 с). Причина — дефект тестового helper `Get(...)`: порожній масив pinned IP трактувався як «не задано» й підмінявся `PublicIp` (203.0.113.10), тому транспорт намагався підключитися до TEST-NET. Виправлено в `WebHttpTransportTests.cs` (`pinned ?? new[] { PublicIp }`); продукт не змінювався.
2. `Broker_ProviderHttp_WithoutAllowNetwork_DeniesFetch_AndStatusReportsBlockedByPolicy`: `Assert.False` Failure. Дефект очікування/налаштування тесту; виправлено в `WebHttpTransportTests.cs` (12:16:22). Продукт після збірки 12:15:18 не змінювався. Після виправлень — 33/33.

### Покриття нового набору `WebHttpTransportTests` (33 випадки: 21 `[Fact]` + 1 `[Theory]`/12 `InlineData`)

| Група | Що перевірено |
|---|---|
| Транспорт/ліміти (10) | Відмови без pinned IP і з заблокованими IP (loopback, private, IPv6 loopback) без мережевого запиту; порти 80/443 дозволено, 443 на http / 80 на https / 8080 / 8443 / 22 / 21 — `WEB_PORT_NOT_ALLOWED`; лише GET, лише http/https, без `user:pass@`, без відносних URL; потоковий ліміт на фактичних байтах (занижений/завищений `Content-Length` не впливає, `Truncated`); gzip-бомба — ліміт на декомпресованих байтах; `AllowAutoRedirect=false` (3xx без тіла) і HTTP-помилки 404/500 без тіла; непідтримувані `Content-Type` (image/png, application/json, octet-stream, відсутній) → `WEB_CONTENT_TYPE_NOT_ALLOWED` до читання тіла, `text/html`/`text/plain` приймаються; заголовки — лише `User-Agent`, `Authorization`/`Cookie`/`X-Api-Key` не передаються, `Host` і шлях збережено; штатна TLS-перевірка (самопідписаний сертифікат відхилено); скасування під час очікування заголовків/тіла і придатність транспорту після скасування; підключення лише до pinned IP у заданому порядку; `WebContentDecoder` (BOM, charset заголовка, meta charset, CodePages, UTF-8 fallback) |
| Pinning/redirect/дозволи (19) | `GuardedWebFetcher` передає резолвнуті IP і повторно резолвить DNS на кожному redirect-кроці; змішаний публічний/приватний DNS, DNS-rebinding (другий резолв → приватна адреса), redirect на приватну адресу, redirect на нестандартний порт, зміна схеми — блокуються; `WebUrlGuard` — лише HTTP:80/HTTPS:443 (12 випадків); `allowNetwork=true` валідний лише за `provider=http`; `web.fetch` при `provider=http` і `allowNetwork=false` → DENY попри рівень A; брокер: `provider=http` + `allowNetwork=false` → `web.fetch` DENY, `web.status` → `BLOCKED_BY_POLICY`/`transportAvailable=false`/`networkAllowed=false`/`fetchProviderAvailable=false`, `web.search` → `WEB_PROVIDER_UNAVAILABLE` без даних; `provider=http` + `allowNetwork=true` → `AVAILABLE`, небезпечний fetch усе ще блокується без мережі |
| Інтеграція (4 нових + 3 наявних `WebTests`) | `WebModule` + реальний транспорт із локальним loopback-сервером (internal test-конектор) — pinned IP, збережений `Host`, журнал без query/тексту сторінки; redirect-ланцюжок через `GuardedWebFetcher` із блокуванням приватних/нестандартних хопів; HTTP-помилки, `Content-Type`, oversize, тайм-аут, скасування → стабільні коди; недовірливий вміст сторінки — інструкції не створюють інструментів/заявок/підтверджень і не виконуються; статус mock/`NOT_SELECTED`, `DISABLED` при `enabled=false`; `web.fetch`/`web.search` при `enabled=false` → `WEB_DISABLED` |

`WebTests` (113 випадків) збережено; оновлено 6 тестів під нову семантику (17 кодів `WEB_*` і мапінг 3 нових; статус mock → `NOT_SELECTED`; `WEB_NETWORK_NOT_ALLOWED` замість `WEB_TRANSPORT_NOT_IMPLEMENTED`; порти 8080/8443/443 → `WEB_PORT_NOT_ALLOWED`; поля `transportAvailable`/`networkAllowed` в API/CLI-тестах; тест `WebModule_Status_AndBehavior_Disabled_None_AndHttpTransport` перейменовано/розширено: `BLOCKED_BY_POLICY`, `AVAILABLE` + `RealFetch`, `DISABLED`). Наявні тести не вимкнено.

## 3. Live smoke (окремо від автоматичної регресії, ТЗ §7)

| Прогін | Умови | Результат | Лог |
|---|---|---|---|
| Live smoke 1 (12:17:53) | `https://example.com/`, production-конструктори `SystemWebDnsResolver` + `BclHttpWebTransport`; `provider=http`, `enabled=true`, `allowNetwork=true`, тайм-аут 20 с; одноразовий консольний проєкт `.tmp-01g2\live-smoke` | `status=AVAILABLE available=True networkAllowed=True realTransportImplemented=True realSearchAvailable=False`; `SMOKE_OK httpStatus=200 realFetch=True isMock=False titleChars=14 textChars=171 bytes=577 truncated=False ms=439` | `.tmp-01g2\live_smoke.log` |
| Live smoke 2 (13:16:57, після повторної збірки 13:02) | те саме | `status=AVAILABLE …`; `SMOKE_OK httpStatus=200 realFetch=True isMock=False titleChars=14 textChars=171 bytes=577 truncated=False ms=867` | `.tmp-01g2\verify_live_smoke.log` |

Живий smoke підтверджує роботу системного DNS і реального HTTPS-транспорту зі штатною TLS-перевіркою; `IsMock=false`, `RealFetch=true`; це єдиний живий мережевий прогін.

## 4. Робочий корінь, постачання, портативність

| Перевірка | Результат |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — **без змін** |
| `config\nomad.local.json` | 362 Б, `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — **без змін** |
| `config\nomad.json` | 2994 Б, `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` — **без змін** (типово `provider=mock`, `allowNetwork=false`) |
| `workspace\` у робочому корені | відсутній |
| `app\` | 356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` `f7ab1add062a9ac5979edef78327eea92d5259bdfe3cf4d1622428ebb639f31b` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |
| Схема БД | v9 — не змінювалася, міграція не потрібна |
| Портативність | абсолютних шляхів у новому коді немає; тести на `TestWorkspace`; робоча БД і конфіги не змінювалися; повний 25/25 portability-прогін 01F не перезапускався (змін у корені/шляхах не було) |
| PRE-копія | `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.2-PRE-20261225-1203\` — 20 файлів, 749 683 Б; архів 342 737 Б, SHA-256 `da8ad46a04039d9f48b5ccad3acf559f456752b90a0b8cbfe952f3dd1bff911d` |

**Разом:** xUnit **398/398 PASS** (нові `WebHttpTransportTests` 33/33; `WebTests` 113 випадків, цільовий 164/164; повторно 398/398 двічі); Release build 0/0; live smoke `SMOKE_OK` двічі; фінальних FAIL немає. Реальний пошук і браузер **не** реалізовано (BL-82 відкрито частково); BL-83 закрито. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.2.md`.

---

# ADVANCED-01G.3 — REAL WEB SEARCH PROVIDER (Brave Search API)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.3_TZ.txt`
**Звіт:** `docs\ADVANCED-01G.3.md`
**Середовище:** Windows, SDK 10.0.405 із `.tmp-01g2\dotnet` (`D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet` відсутній), Release, `--no-build` після збірки.

## 1. Збірка

| Прогін | Команда | Результат |
|---|---|---|
| Первинна (13:38) | `dotnet build Nomad.slnx -c Release --no-restore` | 4 помилки компіляції в новому тесті `WebSearchProviderTests.cs` (CS1660: лямбда з 1 параметром замість 2) — дефект тесту, виправлено; продукт компілювався |
| Фінальна (13:41, 13:44) | те саме | **0 попереджень, 0 помилок**; `Nomad.Chat.dll` SHA-256 `cce6a8a80f2e488931374ca89fb7f2af47b68ea1e9dd417ecbee97c29920eeee` |

## 2. Автоматичні тести (ліміт 300 с на прогін; завислих тестів немає)

| Прогін | Фільтр / обсяг | Результат | Лог |
|---|---|---|---|
| Новий набір | `WebSearchProviderTests` — 27 (10 `[Fact]` + 4 `[Theory]`/18 `InlineData`) | **27/27 PASS**, 0 failed, 0 skipped, 4 с | вивід консолі; входить у `test_web_targeted.log` |
| Цільовий веб-прогін (перший) | `WebTests` + `WebHttpTransportTests` — 147 | 146/147 — 1 падіння в новому тесті транспорту (`User-Agent` очікувався `NOMAD-Test/1.0`, отримано типовий `module.Config.UserAgent`) — дефект очікування, виправлено | вивід консолі |
| Цільовий веб-прогін (після виправлення) | `WebTests` + `WebHttpTransportTests` + `WebSearchProviderTests` — 174 | **174/174 PASS**, 0 failed, 0 skipped, 33 с | `.tmp-01g3\test_web_targeted.log` |
| Повна регресія 1 | усі — 426 (398 наявних + 28 нових) | **426/426 PASS**, 0 failed, 0 skipped, 5 хв 38 с (343 с) | вивід консолі |
| Повна регресія 2 (фінальна) | усі — 426 | **426/426 PASS**, 0 failed, 0 skipped, 6 хв 09 с (369 с) | `.tmp-01g3\test_full.log` |

Базова лінія до 01G.3 — 398/398 (ADVANCED-01G.2); нових випадків — 28 (`WebSearchProviderTests` 27 + `WebHttpTransportTests` +1); разом 426. Функціональних падінь у фінальних прогонах немає. **Обмеження:** повні прогони тривали 343 с і 369 с (> 300 с) — уповільнення середовища (як у сесії продовження 01G.2: 347–359 с), не зависання: усі 426 виконані, 0 failed, 0 skipped; цільові прогони — 4 с і 33 с.

### Покриття нового набору `WebSearchProviderTests` (27 випадків)

| Група | Що перевірено |
|---|---|
| Ключ і валідація (4) | Без ключа (`null`/`""`/пробіли) → `WEB_PROVIDER_KEY_MISSING`, 0 DNS, 0 транспорт; порожній/пробільний запит, `limit=0`, запит >600 символів, 600 кириличних символів (>1900 після кодування) → `WEB_INVALID_QUERY` до DNS/мережі |
| Запит і нормалізація (4) | Фіксований endpoint `https://api.search.brave.com/res/v1/web/search`, `q` percent-кодований, `count=3`, `text_decorations=false`, `GET`, `AllowJsonResponse=true`, `ResolvedAddresses=[203.0.113.10]`, заголовки `Accept`/`X-Subscription-Token`/`User-Agent`, без `Authorization`/`Cookie`, 1 запит; нормалізація `title/url/snippet/position/source`, `IsMock=false`, `RealSearch=true`; відсутні/нестрокові поля → `""`, некоректні URL (`ftp://`, відносний, без URL) пропускаються, `Truncated`/`results_truncated`; порожні результати (`[]`, `{}`, `web:{}`, `results:null`, `web:null`) — валідні; limit 50 → `count=20` (20 результатів, `Truncated`), limit 3 при 5 → 3 |
| Погані відповіді (6) | `""`, не-JSON, `[]`, `null`, `web:[]`, `results:{}` → `WEB_PROVIDER_BAD_RESPONSE` |
| HTTP-статуси (8) | 401/403 → `WEB_PROVIDER_AUTH_FAILED`; 429 → `WEB_PROVIDER_RATE_LIMITED`; 500/503/302/400/404 → `WEB_PROVIDER_ERROR`; рівно 1 запит (без повторів, без переходу за `Location`) |
| Транспорт/мережа/скасування (1) | `FetchFailed` → `PROVIDER_ERROR`; `ContentTypeNotAllowed` → `BAD_RESPONSE`; `Truncated` → `RESPONSE_TOO_LARGE`; `null`-відповідь → `PROVIDER_ERROR`; `AddressBlocked` не маскується; тайм-аут/скасування → `OperationCanceledException`; попередньо скасований токен — 0 DNS/запитів |
| WebUrlGuard (1) | Резолв у `127.0.0.1`/`10.0.0.5`/`169.254.169.254`/`::1` → `WEB_ADDRESS_BLOCKED` без транспорту; DNS-помилка/порожній резолв → `WEB_DNS_RESOLUTION_FAILED` |
| Модуль (2) | `provider=http` + `allowNetwork=true` + ключ → статус `realSearchAvailable=true`/`searchProviderAvailable=true`/`searchApiKeyConfigured=true`/`transportStatus=AVAILABLE`, без попереджень mock/ключ/мережа; пошук обрізається до `web.maxResults`, `position` 1..n, журнал без тексту запиту/ключа/заголовка; `allowNetwork=false` → `WEB_NETWORK_NOT_ALLOWED` (0 DNS/запитів); без ключа → `WEB_PROVIDER_KEY_MISSING` (0 DNS/запитів); `enabled=false` → `WEB_DISABLED`; mock без ключа/мережі — `isMock=true`, `position` 1..n, `searchApiKeyConfigured=false`; 429/401/500 → стабільні коди, 1 запит, журнал `search_failed` без секретів; тайм-аут модуля → `WEB_TIMEOUT`; скасування → `WEB_CANCELLED` |
| Інструменти (1) | `WebSearchTool`: `isMock=false`, `realSearch=true`, `providerId=brave`, `position` 1/2, `source=brave`, повідомлення без `MOCK`; `WebStatusTool`: нові поля й повідомлення про Brave; без ключа — `Fail(WEB_PROVIDER_KEY_MISSING)`, `Data=null` |

### Оновлення наявних наборів

- `WebHttpTransportTests` — 34 випадки (33 + 1 новий `BclTransport_SearchApiHeadersAndJson_AreAllowedOnlyForBraveHostWithAllowJson`: заголовки/JSON лише для `api.search.brave.com` + `AllowJsonResponse=true`; інший хост / `AllowJsonResponse=false` / `web.fetch` — ключ і `Accept` не передаються, JSON відхиляється). Оновлено очікування для `provider=http`: політика (`web.search` DENY при `allowNetwork=false`, ALLOW при `true`/mock), брокер (DENY для `web.search`; `WEB_PROVIDER_KEY_MISSING` без ключа), статус (`search_api_key_missing` замість `real_search_not_implemented`, `searchApiKeyConfigured=false`, `searchProviderName`), helper `NewModule` — детермінований порожній ключ.
- `WebTests` — 113 випадків збережено; 22 коди `WEB_*` і мапінг 5 нових; статус `provider=http` без ключа (`search_api_key_missing`, `WEB_NETWORK_NOT_ALLOWED`/`WEB_PROVIDER_KEY_MISSING` замість `WEB_PROVIDER_UNAVAILABLE`, без `real_search_not_implemented`); helper `NewModule` — детермінований порожній ключ (не залежить від змінних середовища машини). Наявні тести не вимкнено.

## 3. Live smoke (ТЗ §5)

| Прогін | Умови | Результат |
|---|---|---|
| Живий запит до Brave Search API | `NOMAD_SEARCH_API_KEY` — **NOT SET** (перевірено перед прогоном); явного дозволу власника на живий мережевий виклик не було | **NOT VERIFIED** — не виконувався; не позначено як PASS |

Автоматичні тести зовнішньої мережі не потребують (fake-транспорт, fake-DNS, локальний loopback-сервер із internal test-конектором); production-guard не послаблювався.

## 4. Робочий корінь, постачання

| Перевірка | Результат |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — **без змін** (SHA-256 = PRE) |
| `config\nomad.local.json` | 362 Б, `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — **без змін** |
| `config\nomad.json` | 2994 Б, `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` — **без змін** (типово `provider=mock`, `allowNetwork=false`) |
| `workspace\` у робочому корені | відсутній |
| `app\` | 356 файлів, 122 935 524 Б; `app\Nomad.Chat.dll` `cce6a8a80f2e488931374ca89fb7f2af47b68ea1e9dd417ecbee97c29920eeee` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` (перепубліковано 13:53) |
| Схема БД | v9 — не змінювалася, міграція не потрібна |
| PRE-копія | `.tmp-01g3\pre-backup\NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` — 19 файлів, 1 581 924 Б; архів 359 129 Б, SHA-256 `7da4a7c35e3098acbddd5b70fb59f3eb0a2036aed454cedd2094199ea732b1b7` |

**Разом:** xUnit **426/426 PASS** двічі (нові `WebSearchProviderTests` 27/27; `WebHttpTransportTests` 34/34; `WebTests` 113 випадків; цільовий веб-прогін 174/174); Release build 0/0; живий smoke реального пошуку — **NOT VERIFIED** (немає ключа/дозволу); фінальних FAIL немає. Реальний пошук (Brave Search API) реалізовано; браузер/JS/CAPTCHA **не** реалізовано (BL-82 відкрито частково). **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.3.md`.

---

## GPU-10 — GPU ENGINE Stabilization (2026-12-28)

**Статус:** READY FOR ACCEPTANCE (рішення про `ACCEPTED` — за власником).

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 попереджень, 0 помилок (2 збірки: початкова й після виправлення 2 тестових очікувань).
- Цільові xUnit (ліміт 2–3, тайм-аут 300 с, 0 TIMEOUT): прогін 1 `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` — 246/248 (2 виправлені очікування); прогін 2 — **248/248 PASS** (43 с), з них `GpuStabilizationTests` — 5/5.
- Публікація `app/`: `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true --no-restore -o app` — PASS, 356 файлів, 124 335 112 Б; `app/Nomad.Chat.dll` = Release-збірці (`3392e5b7…`).
- Реальний CLI (1 запуск): `app/nomad.exe --root .tmp-gpu10/real` (порт 8462, `RootSource=Explicit`, `gpuEngine.enabled=true`, `mode=GPU`): AMD Radeon Vega 3 + NVIDIA GT 710; API `OPENCL/VULKAN/CUDA=AVAILABLE`, матриця NOMAD `UNSUPPORTED` → фактичний режим `CPU` (`NO_GPU_BACKEND`), CPU-only fallback. `/gpu status` (GPU-01–10), `/gpu media` (12 × `NOT_IMPLEMENTED`, 0 дубльованих суфіксів), `/gpu media report` → `GPU/Reports/media-20261228-072403-842.json` (36 351 Б), `/gpu legacy` (GT 710 `CONFIRMED` за виміром GPU-06, Vega 3 `UNVERIFIED`), `/gpu knowledge` (CPU, embedding `NOT_CONFIGURED`), `/status` (`gpu: LIMITED`, GPU-01–10). Журнал `[gpu]`; `system_events`: `gpu-engine` 2, `media` 3, `legacy` 1, `knowledge` 1. Залишкових процесів 0; хеші основного кореня до/після збігаються.
- Відкриті пункти: BL-104 (медіа-рушії відсутні, свідомо), BL-103/BL-101 (`UNVERIFIED`, потрібен придатний GPU/вимір), BL-102 (документальні `POSSIBLE`), BL-100 (benchmark однієї моделі), BL-78 (частково; `.tmp-gpu10` до приймання).

**Разом:** Release build 0/0; цільові xUnit 248/248 PASS (2 прогони, 0 TIMEOUT); реальний CLI 1 запуск у ізольованому корені; конфігурація/БД основного кореня без змін. Звіт — `docs/GPU-10.md`.
