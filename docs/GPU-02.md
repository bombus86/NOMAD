# NOMAD AI GPU ENGINE — GPU-02: Backend Discovery

**Дата:** 2026-12-26 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (GPU-02: Backend Discovery — виявлення доступних backend, перевірка API, матриця сумісності, Backend Manager, статуси підтримки; без обов'язкового встановлення додаткових компонентів)
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Попередній етап:** GPU-01 Hardware Detection — **ACCEPTED** власником (2026-12-26)
**Приймання:** **ACCEPTED** власником 2026-12-26 («Якщо немає критичних зауважень, тоді я приймаю GPU-02. І можеш тоді розпочинати наступний етап — GPU-03: CPU-GPU Execution Mode.»); критичних зауважень не було; продовження — етап GPU-03 (`docs/GPU-03.md`).

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — **NO APPLICABLE DEFECTS**: відкриті пункти BACKLOG (BL-81 — шаблон «files», BL-67 — візуальний прогін вкладки «Інструменти», BL-78 — прибирання тестових копій після приймання, BL-84…BL-86 — веб/пошук/портативна збірка, BL-88…BL-90 — відкладені обмеження GPU-01) не є підтвердженими малими дефектами коду в межах цього ТЗ. Дефектів продукту за міні-завданням не знайдено; єдине падіння першого прогону нових тестів GPU-02 виправлено в основному завданні (див. §5 FIXED).

## 2. Що реалізовано

### 2.1. Обсяг GPU-02 (лише виявлення backend, перевірка API, матриця, Backend Manager)

Реалізовано **виявлення доступних backend, перевірку API, матрицю сумісності, Backend Manager і статуси підтримки**. Не реалізовано свідомо (наступні етапи GPU-03+): режими виконання CPU-GPU/GPU/AUTO, завантаження й ініціалізація GPU backend, виконання обчислень на GPU, GPU offloading LLM, benchmark, планувальник, memory manager, fallback-виконання. Прискорення GPU — `NOT_IMPLEMENTED`; фактичний режим — завжди `CPU`; вибраний backend — `CPU`. Драйвери й додаткові компоненти не встановлювалися; мережа не використовувалася; обчислення на GPU не виконувалися.

### 2.2. Контракти (`src/Nomad.Chat/Gpu/GpuBackendContracts.cs`, новий)

- `GpuOperations`: `LLM_INFERENCE`, `EMBEDDINGS`, `VECTOR_SEARCH`, `IMAGE_PROCESSING`, `AUDIO_PROCESSING`, `MATH` (типи операцій матриці, ТЗ §6.6, §8).
- `GpuApiStatuses` (стан перевірки API): `AVAILABLE`, `NO_DRIVER`, `NO_BACKEND`, `FAILED`, `UNKNOWN`, `NOT_APPLICABLE` (CPU).
- `GpuApiDevice` (Name, Vendor, DeviceType, ApiVersion, DriverVersion, MemoryBytes?, Source, Note) — пристрій, який повернув API.
- `GpuApiProbeOutcome` (Backend, LibraryName, LibraryStatus, LibraryVersion, ApiStatus, Detail, Evidence, Devices, Extensions, DurationMs), `IGpuApiProbe { Backend; Probe(); }`.
- `GpuBackendInfo` (Backend, DisplayName, ApiStatus, LibraryName/Status/Version, `SupportStatus` — статус із 8 статусів ТЗ §6.6, Reason, Devices, Evidence, Extensions, DurationMs).
- `GpuOperationSupport` (Backend, Operation, Status, Reason), `GpuCompatibilityMatrix` (GeneratedAt, Entries, Notes).
- `GpuBackendDiscoveryReport` (GeneratedAt, Platform, HardwareSummary, DurationMs, PreferredBackend, SelectedBackend, SelectionReason, Backends, Matrix, AccelerationImplemented=false, AccelerationStatus, Notes).
- `GpuEngineStatus` розширено: `PreferredBackend`, `SelectedBackend`, `BackendSummary`.

### 2.3. Перевірка API (`src/Nomad.Chat/Gpu/GpuApiProbes.cs`, новий)

- `GpuProbeFacts`: факти файлової системи (System32), версія файлу з `FileVersionInfo`, імена значень реєстру HKLM (лише читання, без адмінправ).
- `CpuBackendProbe` — обов'язковий CPU backend: `ApiStatus=NOT_APPLICABLE`, `LibraryStatus=PRESENT` (NOMAD CPU engine: llama.cpp CPU-only, embeddings, семантичний/векторний пошук).
- `OpenClApiProbe` — `OpenCL.dll` (наявність, версія), реєстр `OpenCL\Vendors` (64/32), реальне опитування API через `NativeLibrary`: `clGetPlatformIDs`, `clGetPlatformInfo`, `clGetDeviceIDs`, `clGetDeviceInfo` (назва, вендор, тип GPU/CPU/ACCELERATOR/CUSTOM, версія OpenCL, версія драйвера, global memory, compute units). Без платформ/пристроїв → `NO_DRIVER`; помилка виклику/завантаження → `FAILED`; пристрої є → `AVAILABLE`.
- `VulkanApiProbe` — `vulkan-1.dll` (наявність, версія), реєстр `Vulkan\Drivers` (+ WOW6432Node) з перевіркою існування ICD-файлів, реальне опитування loader'а: `vkEnumerateInstanceVersion`, `vkEnumerateInstanceExtensionProperties`, `vkCreateInstance`, `vkEnumeratePhysicalDevices`, `vkGetPhysicalDeviceProperties` (назва, тип, vendor/device ID, версія Vulkan, driverVersion з декодуванням за вендором), `vkDestroyInstance`. `VK_ERROR_INCOMPATIBLE_DRIVER` або 0 пристроїв → `NO_DRIVER`; пристрої є → `AVAILABLE`.
- `CudaApiProbe` — `nvcuda.dll` (бібліотека драйвера NVIDIA): відсутня → `NO_DRIVER` (драйвер NVIDIA відсутній); присутня → `cuInit`, `cuDriverGetVersion`, `cuDeviceGetCount`, `cuDeviceGetName`, `cuDeviceTotalMem`, `cuDeviceGetAttribute` (compute capability). Гілка не виконувалася на реальній NVIDIA (її немає на машині) — див. DEFERRED.
- `SyclApiProbe` — перевірка наявності відомих бібліотек `sycl*.dll` без завантаження; backend SYCL у NOMAD не реалізовано (не обов'язковий для першої версії) → `NO_BACKEND`.
- Усі нативні виклики — лише читання даних API (жодних обчислень, створення контекстів/черг, виділення пам'яті); бібліотеки звільняються у `finally`; винятки перехоплюються й перетворюються на `FAILED` з деталлю.

### 2.4. Backend Manager і правила (`src/Nomad.Chat/Gpu/GpuBackendManager.cs`, новий)

- `GpuSupportRules.Evaluate(outcome)` → `(SupportStatus, Reason)`: `NOT_APPLICABLE` → `SUPPORTED`; `FAILED` → `FAILED`; `NO_DRIVER` → `NO_DRIVER`; `NO_BACKEND` → `NO_BACKEND`; `AVAILABLE` → **`UNSUPPORTED`** з поясненням «API … доступний (перевірка GPU-02), але виконання обчислень на … у NOMAD не реалізовано (GPU-03+); обчислення виконуються на CPU»; інше → `UNKNOWN`. Отже, жоден GPU backend не отримує `SUPPORTED`/`PARTIAL`/`EXPERIMENTAL` без фактичного тестування (ТЗ §19).
- `GpuSupportRules.CpuOperation(op)`: `LLM_INFERENCE`, `EMBEDDINGS`, `VECTOR_SEARCH` → `SUPPORTED` (реальні CPU-рушії NOMAD); `IMAGE_PROCESSING`, `AUDIO_PROCESSING`, `MATH` → `UNSUPPORTED` (операції в NOMAD не реалізовано).
- `GpuSupportRules.GpuOperation(backend, op)`: успадковує статус backend; для `UNSUPPORTED` пояснює операцію.
- `GpuBackendManager`: набір перевірок `DefaultProbes()` = CPU, OpenCL, Vulkan, CUDA, SYCL; `GetReport(refresh, preferredBackend, hardwareSummary, platform)` з кешуванням результатів перевірки; ізоляція винятків і `null`-результатів → `FAILED`; побудова матриці 5 backend × 6 операцій = 30 осередків; `SelectBackend(preferred, backends)` — `CPU`/`AUTO` → CPU; явний GPU backend: `SUPPORTED`/`PARTIAL`/`EXPERIMENTAL` → він, інакше CPU з причиною (запитаний статус, fallback); невідоме ім'я → CPU; `Initialize(selected)` — у GPU-02 ініціалізується лише CPU backend (GPU backend не завантажуються); `Shutdown()` — скидання стану й кешу; `IsInitialized`, `InitializedBackend`.

### 2.5. Модуль, команди, статус, журнал

- `GpuModule`: `GetBackends(refresh)` — перший виклик у процесі або `refresh` виконує перевірку (кеш у пам'яті процесу), журналює «Початок перевірки backend.» / «Початок повторної перевірки backend.», «Перевірку backend завершено: CPU=SUPPORTED, …; тривалість N мс.», «Вибір backend: CPU — …», «Backend Manager: ініціалізовано CPU backend; GPU backend у GPU-02 не завантажуються (GPU-03+).», «Матрицю сумісності збережено: GPU/Cache/compatibility-matrix.json.»; зберігає локальну матрицю в `<корінь>/GPU/Cache/compatibility-matrix.json` (помилки запису ізолюються); записує `system_events` (`kind="gpu"`, `source="gpu-engine"`, «Перевірка backend: …; вибрано CPU», meta: selected/preferred/acceleration/operations/backend1..N). Помилка перевірки не блокує NOMAD (CPU-only, `SelectedBackend=CPU`). `GetStatus()` додає `PreferredBackend`, `SelectedBackend`, `BackendSummary` (після перевірки в цій сесії).
- `ChatService`: `/gpu backends` → `gpu_backends`; `/gpu detect` тепер повторює і виявлення обладнання, і перевірку backend (вивід `Info` + рядок `Backend: …; вибрано CPU.`).
- `GpuTexts`: `Backends(report, config, lang)` (uk/ru/en) — платформа, обладнання, тривалість, блоки `[BACKEND] DisplayName — STATUS` (API, бібліотека, причина, пристрої API, розширення API, факти, тривалість), матриця рядками `BACKEND: OP=STATUS; …`, рядки «Backend (запит/вибрано)», «Прискорення GPU: NOT_IMPLEMENTED…», «NOMAD працює у CPU-only режимі…»; `BackendSummary`, `BackendsLine`; оновлені `Info`/`Status`/`Help` (додано `/gpu backends`).
- `SystemStatusService`: `Detail` компонента `gpu` — «NOMAD GPU ENGINE (GPU-01–02): виявлення обладнання та перевірка backend; прискорення GPU не реалізовано — обчислення на CPU…; backend: … або перевірка не виконувалася в цій сесії (див. /gpu backends)».
- `GpuDetector.DescribePlatform()` став `public static`; примітка звіту про обладнання уточнена (статус підтримки — у `/gpu backends`).

## 3. Перевірки

### 3.1. Збірка

- `dotnet build Nomad.slnx -c Release --no-restore`: **PASS**, 0 попереджень, 0 помилок (47,68 с — повна збірка після змін; повторна після правки тексту причини — 10,38 с; збірка тестів — 11,22 с).

### 3.2. Автоматичні тести (xUnit, Release, тайм-аут 300 с)

| Запуск | Фільтр | Результат | Тривалість | Лог |
|---|---|---|---|---|
| run1 | `GpuTests` + `GpuBackendTests` | 66/67 PASS, 1 failed (очікування тесту матриці: CPU IMAGE/AUDIO/MATH помилково очікувались SUPPORTED — виправлено) | 48,9 с | `.tmp-gpu02/test-run1.log` |
| run2 | `GpuTests` + `GpuBackendTests` | **67/67 PASS**, 0 failed/skipped | 34,8 с | `.tmp-gpu02/test-run2.log` |
| run3 (регресія) | `GpuTests\|GpuBackendTests\|ConfigTests\|HelpTextTests\|ApiIntegrationTests\|MinimalChatTests` | **90/90 PASS**, 0 failed/skipped | 1 м 50 с | `.tmp-gpu02/test-run3-regression.log` |

Тайм-аутів не було. Новий `tests/Nomad.Tests/GpuBackendTests.cs` — 31 випадок: правила статусів (AVAILABLE → UNSUPPORTED; мапінг NO_DRIVER/NO_BACKEND/FAILED/UNKNOWN/невідоме; CPU → SUPPORTED; CPU-операції); Backend Manager (матриця 5×6, статуси клітинок, вибір CPU, `NOT_IMPLEMENTED`; кеш до `refresh`; ізоляція винятку проби → FAILED; `null` → FAILED; явний GPU backend → fallback на CPU з причиною; явний CPU; невідоме ім'я; явний GPU при `SUPPORTED` → вибрано; відсутність GPU → CPU; `Initialize`/`Shutdown`); реальні проби на цій машині (`DefaultProbes` — 5 backend, статуси, CPU=SUPPORTED, жоден GPU не SUPPORTED, матриця 30; CPU → NOT_APPLICABLE; SYCL → NO_BACKEND); формат фактів (маска типів OpenCL, версії/типи Vulkan); модуль (кеш, журнал, файл `GPU/Cache/compatibility-matrix.json` з 30 осередками, `refresh`, `GetStatus` з backend-полями, `EffectiveMode=CPU` при `CPU-GPU`/`OPENCL`); тексти uk/ru/en; команда `/gpu backends` у застосунку (вивід, `/gpu status`, `en`, `/gpu detect`, журнал, `system_events`); `/help`.

### 3.3. Реальний запуск (ізольований корінь `.tmp-gpu02/real`, порт 8452)

Портативний `app/nomad.exe`, ізольований корінь (власні `config/nomad.json` з портом 8452, `nomad.root`, `data/nomad.db`), вивід — `.tmp-gpu02/real-cli-out.log` (перший) і `.tmp-gpu02/real-cli-out2.log` (після фінальної публікації), exit code 0:

- `/gpu info`: без змін по суті — `DETECTED: 1`, Intel(R) HD Graphics 4600 (86 мс), примітка «Обчислювальні можливості: UNKNOWN (не перевіряються; статус підтримки — /gpu backends)», внизу «у GPU-01–GPU-02 реалізовано виявлення обладнання та перевірку backend…».
- `/gpu backends` (тривалість перевірки **193 мс** у першому прогоні, **118 мс** після фінальної публікації):
  - **[CPU] CPU — SUPPORTED**, `API: NOT_APPLICABLE`, бібліотека `NOMAD CPU engine — PRESENT`; факти: обов'язковий CPU backend NOMAD (llama.cpp CPU-only, embeddings, семантичний/векторний пошук).
  - **[OPENCL] OpenCL — UNSUPPORTED**: `API: AVAILABLE; бібліотека: OpenCL.dll — PRESENT (3.0.6.0)`; реєстр `OpenCL\Vendors (64): IntelOpenCL64.dll`, `(32): IntelOpenCL32.dll`; платформа `Intel(R) OpenCL; Intel(R) Corporation; OpenCL 1.2`; **пристрої API (2):** `Intel(R) HD Graphics 4600 (GPU); OpenCL 1.2; драйвер 20.19.15.4531; пам'ять 1.59 GB (1708759450 B); compute units 20` і `Intel(R) Core(TM) i3-4330TE CPU @ 2.40GHz (CPU); OpenCL 1.2 (Build 10094); драйвер 5.2.0.10094; пам'ять 7.43 GB (7979446272 B); compute units 4`; причина: API доступний, але виконання на OpenCL у NOMAD не реалізовано (GPU-03+); 165 мс.
  - **[VULKAN] Vulkan — NO_DRIVER**: `vulkan-1.dll — PRESENT (1.3.300.0)`; реєстр `Vulkan\Drivers`: ICD не зареєстровано; версія loader (instance) `1.3.301`; розширень instance 4 (`VK_EXT_debug_report`, `VK_EXT_debug_utils`, `VK_KHR_portability_enumeration`, `VK_LUNARG_direct_driver_loading`); `vkCreateInstance → VK_ERROR_INCOMPATIBLE_DRIVER`; 16 мс.
  - **[CUDA] CUDA — NO_DRIVER**: `nvcuda.dll — ABSENT` (драйвер NVIDIA не встановлено); 2 мс.
  - **[SYCL] SYCL — NO_BACKEND**: `sycl.dll`, `sycl6.dll`…`sycl9.dll` відсутні; backend не реалізовано (не обов'язковий для першої версії); 1 мс.
  - **Матриця сумісності (backend × операція), 30 осередків:** `CPU: LLM_INFERENCE=SUPPORTED; EMBEDDINGS=SUPPORTED; VECTOR_SEARCH=SUPPORTED; IMAGE_PROCESSING=UNSUPPORTED; AUDIO_PROCESSING=UNSUPPORTED; MATH=UNSUPPORTED`; `OPENCL: усі 6 = UNSUPPORTED`; `VULKAN: усі 6 = NO_DRIVER`; `CUDA: усі 6 = NO_DRIVER`; `SYCL: усі 6 = NO_BACKEND`.
  - `Backend (запит): AUTO`; `Backend (вибрано): CPU — AUTO: жоден GPU backend не реалізовано для виконання в NOMAD (GPU-03+); обрано обов'язковий CPU backend.`; `Прискорення GPU: NOT_IMPLEMENTED…`; `NOMAD працює у CPU-only режимі…`.
- `/gpu status`: `Режим (конфігурація): CPU`, `Фактичний режим: CPU`, `Прискорення GPU: NOT_IMPLEMENTED`, `Backend (запит): AUTO`, `Backend (вибрано): CPU`, `Backend: CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND`.
- Журнал `.tmp-gpu02/real/data/logs/nomad-20261226.log`: `[gpu] Початок перевірки backend.` (15:34:19.693 / 15:36:49.603), `Перевірку backend завершено: CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND; тривалість 193 мс` (118 мс), `Вибір backend: CPU — …`, `Backend Manager: ініціалізовано CPU backend; GPU backend у GPU-02 не завантажуються (GPU-03+).`, `Матрицю сумісності збережено: GPU/Cache/compatibility-matrix.json.`
- Локальна матриця: `.tmp-gpu02/real/GPU/Cache/compatibility-matrix.json` (16 263 Б, `SelectedBackend=CPU`, 5 backend, 30 осередків, `AccelerationImplemented=false`).
- Після завершення: процесів `nomad` — 0, порт 8452 вільний.

### 3.4. Робочий корінь і портативність

- `data/nomad.db` — 2 379 776 Б, SHA-256 `b00fe691abc11378…` — **без змін**; `config/nomad.local.json` — 362 Б, `fbfeb2b78298fc34…` — **без змін**; `config/nomad.json` — 3456 Б, `eeca6003cd9c4634…` — **без змін** (у GPU-02 конфігурація не змінювалася).
- `app/` — 356 файлів, 123 741 596 Б, self-contained win-x64 Release; `app/Nomad.Chat.dll` `d69ed7daef903ea1…` = Release-збірці, `app/Nomad.Core.dll` `dd24eaeaf948a943…` = Release-збірці.
- Ізольований тестовий корінь `.tmp-gpu02/real` не видалявся — прибрати після приймання власником (BL-78). Попередній `.tmp-gpu01/real` також залишається до прибирання.
- PRE-копія стану до GPU-02 окремо не створювалася (зміни вносилися після приймання GPU-01; копії файлів до GPU-01 — `.tmp-gpu01/pre/`); робочі конфіги й БД не змінювалися.

## 4. Змінені файли

- `src/Nomad.Chat/Gpu/GpuBackendContracts.cs`, `GpuApiProbes.cs`, `GpuBackendManager.cs` (нові)
- `src/Nomad.Chat/Gpu/GpuContracts.cs` (`GpuEngineStatus`: PreferredBackend, SelectedBackend, BackendSummary)
- `src/Nomad.Chat/Gpu/GpuDetector.cs` (`DescribePlatform` public; примітка звіту)
- `src/Nomad.Chat/Gpu/GpuModule.cs` (GetBackends, кеш матриці, журнал, system_events, GetStatus)
- `src/Nomad.Chat/Gpu/GpuTexts.cs` (Backends, BackendSummary, BackendsLine; Info/Status/Help)
- `src/Nomad.Chat/ChatService.cs` (`/gpu backends`, `/gpu detect` з перевіркою backend)
- `src/Nomad.Api/SystemStatusService.cs` (Detail компонента `gpu`)
- `tests/Nomad.Tests/GpuBackendTests.cs` (новий, 31 випадок)
- `GPU/INFO.md` (стан GPU-01–02)
- `app/` (перепубліковано self-contained)
- `docs/GPU-02.md` (новий), `docs/GPU-01.md` (позначка про приймання), `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`

## 5. Фінальний звіт NEQCS

- **IMPLEMENTED:** GPU-02 Backend Discovery — виявлення 5 backend (CPU, OpenCL, Vulkan, CUDA, SYCL), перевірка API (факти файлу/реєстру + реальні виклики OpenCL/Vulkan; CUDA-гілка за наявності `nvcuda.dll`), 8 статусів підтримки ТЗ §6.6, локальна матриця сумісності 5×6 (30 осередків) із причиною на кожен осередок, Backend Manager (кеш, ізоляція помилок, вибір backend, ініціалізація CPU, shutdown), `/gpu backends`, оновлений `/gpu detect`, `/gpu status` з backend-полями, збереження `GPU/Cache/compatibility-matrix.json`, журнал `[gpu]` і `system_events`, оновлений компонент `gpu` у `/status`, `GPU/INFO.md`. Прискорення GPU — `NOT_IMPLEMENTED`; вибраний backend — CPU; GPU-03+ не реалізовувалися.
- **TESTED:** Release build 0/0; `GpuTests` + `GpuBackendTests` 67/67 PASS; цільова регресія 90/90 PASS; реальний запуск `app/nomad.exe` в ізольованому корені: `/gpu backends` — CPU=SUPPORTED, OPENCL=UNSUPPORTED (API AVAILABLE, OpenCL.dll 3.0.6.0, 2 пристрої: HD Graphics 4600 GPU і Core i3-4330TE CPU), VULKAN=NO_DRIVER (loader 1.3.300.0/1.3.301, 4 розширення, `VK_ERROR_INCOMPATIBLE_DRIVER`), CUDA=NO_DRIVER (`nvcuda.dll` відсутня), SYCL=NO_BACKEND; матриця 30 осередків; вибрано CPU; `/gpu status`; журнал і `GPU/Cache/compatibility-matrix.json`.
- **TEST RUNS:** 3 цільові xUnit-прогони (run1 66/67, run2 67/67, run3 регресія 90/90), 3 збірки Release (47,68 с; 10,38 с; 11,22 с — усі 0/0), 2 публікації `app/` (356 файлів; фінальна 123 741 596 Б), 2 реальні прогони CLI в ізольованому корені (обидва exit 0; другий — на фінальному бінарнику). Повний набір тестів не перезапускався — NEQCS: цільові прогони.
- **TIMEOUTS:** 0 (найдовший прогін 1 м 50 с; перевірка backend наживо 118–193 мс).
- **FIXED:** (1) очікування тесту матриці (CPU IMAGE_PROCESSING/AUDIO_PROCESSING/MATH помилково очікувались `SUPPORTED` замість `UNSUPPORTED` — виправлено в тесті); (2) формулювання причини `UNSUPPORTED` для OpenCL у тексті («API OPENCL» → «API OpenCL» через `DisplayName`), перевірено run3 і повторним реальним прогоном. Дефектів продукту попередніх етапів не знайдено.
- **DEFERRED:** GPU-03+ (режими CPU/CPU-GPU/GPU/AUTO, єдиний інтерфейс виконання, завантаження/ініціалізація GPU backend, fallback manager, offloading LLM, benchmark, планувальник, memory manager); гілка `CudaApiProbe` не перевірена на реальній NVIDIA (на машині немає NVIDIA GPU/драйвера) — UNVERIFIED на реальному обладнанні; `VulkanApiProbe` на машині без Vulkan ICD перевірив лише гілку `NO_DRIVER` (гілка з фізичними пристроями — UNVERIFIED на реальному ICD); обсяг пам'яті Vulkan і розширення пристроїв у GPU-02 не запитувалися; SYCL не реалізовано (не обов'язковий для першої версії); прибирання `.tmp-gpu01`, `.tmp-gpu02` — після приймання (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (відкриті BL-81/BL-67/BL-78/BL-84…BL-90 не є малими дефектами коду цього обсягу).
- **RESOURCE STATUS:** Windows 10.0.26300 x64, Intel(R) Core(TM) i3-4330TE CPU @ 2.40GHz (4 логічних ядра), Intel(R) HD Graphics 4600 (8086:0412, драйвер 20.19.15.4531), ~7,8 ГБ RAM; перевірка backend — 118–193 мс, без адмінправ, без мережі, без встановлення драйверів/компонентів, без обчислень на GPU; усі дані — в корені NOMAD (`app/` 356 файлів, 123 741 596 Б; `GPU/Cache/compatibility-matrix.json`; `.tmp-gpu02/`).
- **FINAL STATUS:** **IMPLEMENTED / READY FOR ACCEPTANCE** (не `ACCEPTED`; рішення за власником NOMAD). Наступний етап (GPU-03) не розпочинався.
