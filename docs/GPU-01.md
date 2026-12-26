# NOMAD AI GPU ENGINE — GPU-01: Hardware Detection

**Дата:** 2026-12-26 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (§23: перший і єдиний етап — GPU-01 Hardware Detection)
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення про приймання — за власником; `ACCEPTED` не оголошувався)
**Приймання:** **ACCEPTED** власником 2026-12-26; продовження — етап GPU-02 (`docs/GPU-02.md`).

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — **NO APPLICABLE DEFECTS**: відкриті пункти BACKLOG (BL-81 — шаблон «files», BL-67 — візуальний прогін вкладки «Інструменти», BL-78 — прибирання тестових копій після приймання, BL-84…BL-86 — веб/пошук/портативна збірка) не є підтвердженими малими дефектами коду в межах цього ТЗ і не вибиралися. Дефектів продукту за міні-завданням не знайдено; 4 падіння першого прогону нових тестів GPU-01 виправлено в основному завданні (див. §5 FIXED).

## 2. Що реалізовано

### 2.1. Обсяг GPU-01 (лише виявлення обладнання)

Реалізовано **тільки виявлення графічного обладнання, факти про нього та звіт**. Не реалізовано свідомо (наступні етапи GPU-02…GPU-10): вибір backend, обчислення на GPU, GPU offloading LLM, benchmark, матриця сумісності, планувальник, memory manager, fallback-виконання. Прискорення GPU має статус `NOT_IMPLEMENTED`, фактичний режим обчислень — завжди `CPU` (CPU-only). Відповідно до §23 специфікації: «До завершення GPU-01 не переходити до реалізації GPU offloading, benchmark або запуску LLM на GPU» — не переходилося.

Принципи, дотримані в коді: жодних вигаданих характеристик (невідоме → `UNKNOWN`, не `0` і не припущення); жодного автоматичного встановлення драйверів/завантаження бібліотек; жодних захардкоджених літер дисків; усі дані — у межах кореня NOMAD; GPU — опціональний прискорювач, його відсутність не блокує NOMAD.

### 2.2. Контракти та детектор

- `src/Nomad.Chat/Gpu/GpuContracts.cs` (новий):
  - `GpuDetectionStatuses` (`DETECTED`, `NO_GPU`, `NOT_SUPPORTED`, `FAILED`, `UNKNOWN`), `GpuModes` (`CPU`, `CPU-GPU`, `GPU`, `AUTO`), `GpuBackends` (`AUTO`, `CPU`, `OPENCL`, `VULKAN`, `CUDA`, `SYCL`), `GpuDeviceTypes` (`INTEGRATED`, `DISCRETE`, `UNKNOWN`), `GpuSupportStatuses` (8 статусів із §6.2), `GpuLibraryStatuses` (`PRESENT`, `ABSENT`, `UNKNOWN`), `GpuAccelerationStatuses` (`NOT_IMPLEMENTED`).
  - `GpuRawAdapter` (сирі дані джерела), `GpuDeviceInfo` (Index, Name, Vendor, VendorId, DeviceId, обчислюваний `PciId`, Architecture + `ArchitectureSource`, DriverVersion, DriverDate, `ReportedMemoryBytes` (ulong?), `MemoryStatus`, `MemorySource`, Type + `TypeSource`, `ComputeStatus`, Source, Note).
  - `GpuApiLibraryInfo` (Api, Library, Status, Evidence), `GpuHardwareReport` (GeneratedAt, Platform, DetectionStatus, DetectionDetail, Source, Devices, ApiLibraries, `AccelerationImplemented=false`, `AccelerationStatus`, DetectionDurationMs, Notes).
  - `GpuEngineStatus` (Enabled, ConfiguredMode, `EffectiveMode=CPU`, AccelerationImplemented, AccelerationStatus, CpuFallback, Hardware).
  - `IGpuHardwareSource { SourceName; ReadAdapters(); }`, `IGpuDetector { Detect(); }`.
- `src/Nomad.Chat/Gpu/GpuDetector.cs` (новий):
  - `WindowsRegistryGpuSource : IGpuHardwareSource` — читання `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}` (4-значні підключі): `DriverDesc`, `ProviderName`, `DriverVersion`, `DriverDate`, `MatchingDeviceId`, `HardwareInformation.qwMemorySize` (long/int), інакше `HardwareInformation.MemorySize` (int/long/byte[4]); без прав адміністратора, без викликів драйверів/API, без зовнішніх залежностей; `SecurityException`/`UnauthorizedAccessException`/`IOException`/`InvalidCastException` перехоплюються.
  - `GpuDetector : IGpuDetector` — ін'єктовні `IGpuHardwareSource`, `fileExists`, `isWindows`, `clock`. Логіка: не-Windows → `NOT_SUPPORTED` без звернення до джерела; виняток джерела → `FAILED`-звіт (не виняток); нормалізація: PCI ID з `MatchingDeviceId` (`ven_XXXX`/`dev_XXXX`), виробник із таблиці за PCI ID, якщо `ProviderName` відсутній; архітектура — з локальної таблиці відомих PCI ID (`GpuKnownDevices`: Intel HD 2000/3000/2500/4000/4600/4400/530/520/630/620/UHD 630, NVIDIA GTX 750 Ti/750/GT 710/GT 1030), інакше `UNKNOWN`; тип — евристика `ClassifyType` із `TypeSource="heuristic:vendor"` (Intel Arc → DISCRETE, інші Intel → INTEGRATED; NVIDIA → DISCRETE; AMD RX/FirePro → DISCRETE, Radeon graphics/Vega iGPU → INTEGRATED; інше → UNKNOWN); пам'ять — лише якщо > 0 (`MemoryStatus="REPORTED"`, `MemorySource`), інакше `UNKNOWN`; примітка для інтегрованих GPU про спільну системну пам'ять; `ComputeStatus="UNKNOWN"` (у GPU-01 не перевіряється).
  - Наявність бібліотек API — лише перевірка існування файлу `System32\OpenCL.dll`, `vulkan-1.dll`, `nvcuda.dll` (`PRESENT`/`ABSENT`, `Evidence` — шлях або null), без завантаження бібліотек і без перевірки сумісності (прямо зазначено в `Notes` звіту).
- `src/Nomad.Chat/Gpu/GpuTexts.cs` (новий): тексти uk/ru/en — `Info`, `Status`, `Help`, `ReportSaved`, `Error`, `Memory`, `TypeName`, `Summary`. Ключові рядки: «Режим: налаштовано CPU; фактично CPU», «Прискорення GPU: NOT_IMPLEMENTED — у GPU-01 реалізовано лише виявлення обладнання; обчислення виконуються на CPU (CPU-only).», «NOMAD працює у CPU-only режимі; GPU не використовується для обчислень.»
- `src/Nomad.Chat/Gpu/GpuModule.cs` (новий): кешування результату виявлення (lock), `GetReport(refresh)`, `GetStatus()`, `SaveReport()` → `<root>/GPU/Reports/hardware-<UTC yyyyMMdd-HHmmss-fff>.json` (indented JSON), журналювання `[gpu]` і `system_events` (`kind="gpu"`, `source="gpu-engine"`, meta: status/devices/acceleration/source/device1..8). Винятки детектора ізольовано (`Warn`), NOMAD працює далі. `LogSource="gpu"`, `EventKind="gpu"`.

### 2.3. Конфігурація `gpuEngine`

- `src/Nomad.Core/Configuration/NomadConfig.cs`: `NomadConfig.GpuEngine` + клас `GpuEngineConfig`: `Enabled=false`, `Mode="CPU"`, `PreferredBackend="AUTO"`, `PreferredDevice="AUTO"`, `CpuFallback=true`, `BenchmarkEnabled=true`, `BenchmarkOnStartup=false`, `AllowExperimental=false`, `GpuLayers="AUTO"`, `MaxConcurrentOperations=1`, `DetectTimeoutMs=5000`, `InitTimeoutMs=30000`, `BenchmarkTimeoutMs=300000`, `OperationTimeoutMs=300000`, `ProcessStopTimeoutMs=5000`.
- `Normalize`: `GpuEngine ??= new()`; `Mode`/`PreferredBackend`/`GpuLayers` — upper+trim; `PreferredDevice` — trim.
- `Validate`: `mode` ∈ CPU/CPU-GPU/GPU/AUTO; `preferredBackend` ∈ AUTO/CPU/OPENCL/VULKAN/CUDA/SYCL; `preferredDevice` непорожній ≤ 100; `gpuLayers` = `AUTO` або ціле 0–999; `maxConcurrentOperations` 1–8; `detectTimeoutMs` 100–60000; `initTimeoutMs` 1000–600000; `benchmarkTimeoutMs` 1000–600000; `operationTimeoutMs` 1000–600000; `processStopTimeoutMs` 500–60000. Помилки з префіксом `gpuEngine.<field>:`.
- `config/nomad.json`: додано лише секцію `gpuEngine` з типовими значеннями (файл 3456 Б, SHA-256 `eeca6003cd9c4634…`); `config/nomad.local.json` і `data/nomad.db` не змінювалися.

### 2.4. Інтеграція

- `src/Nomad.Chat/ChatService.cs`: поле/властивість `GpuModule`; команда `/gpu` (`GpuCommand`): без аргументів і `info` → звіт про обладнання; `status` → стан; `detect` → повторне виявлення (`refresh`); `report` → збереження JSON у `GPU/Reports/` (без кореня → чесна помилка `ValidationFailed`); `help`/`?` → довідка; інше → помилка використання. У режимі автовизначення мови для порожніх/ASCII-аргументів використовується `UiLanguage` (uk типово). Винятки `IOException`/`UnauthorizedAccessException`/`ArgumentException` → журнал `Warn` і локалізована помилка.
- `src/Nomad.Chat/ChatTexts.cs`: у `/help` додано рядок `/gpu — NOMAD GPU ENGINE (інформація про обладнання; режим CPU)` (uk/ru/en).
- `src/Nomad.Api/NomadApplication.cs`: `GpuModule Gpu`; створення в `Create`; на старті — автоматичне виявлення `gpu.GetReport()` (кеш; помилки ізольовані, не блокують запуск).
- `src/Nomad.Api/SystemStatusService.cs`: компонент `gpu` («NOMAD GPU ENGINE») у `/status`: `DISABLED`, якщо `enabled=false`, інакше `LIMITED`; `Detail` — GPU-01 лише виявлення, прискорення не реалізовано, «Режим: налаштовано X, фактично CPU; виявлення: …; бібліотеки API: …».
- `GPU/` (новий): `INFO.md` + `Backends/`, `Profiles/`, `Benchmarks/`, `Cache/`, `Reports/` (`.gitkeep`; у `Reports/` пишуться звіти).

### 2.5. Журналювання

Кореневий журнал `data/logs/nomad-*.log`, джерело `[gpu]`: «Початок виявлення GPU.», «Початок повторного виявлення GPU.», «Виявлення GPU завершено: {summary}; тривалість {ms} мс.», «Звіт про обладнання збережено: GPU/Reports/…», попередження при ізольованій помилці. `system_events`: `kind="gpu"`, `source="gpu-engine"`.

## 3. Перевірки

### 3.1. Збірка

- `dotnet build Nomad.slnx -c Release --no-restore` (SDK 10.0.405, локальний інструмент розробки `C:\Users\bombu\.dotnet\`): **PASS**, 0 попереджень, 0 помилок (15,91 с — перша повна збірка після змін; повторна контрольна збірка 4,64 с, `.tmp-gpu01/build.log`). Попередження CA1416 (реєстрові API) усунуто атрибутами `[SupportedOSPlatform("windows")]`.
- Публікація `app/`: `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` — **PASS**, 356 файлів, 123 659 400 Б (`.tmp-gpu01/publish.log`); `app/Nomad.Chat.dll` = `c19cc7d14654a98f…` = Release-збірці, `app/Nomad.Core.dll` = `dd24eaeaf948a943…` = Release-збірці.

### 3.2. Автоматичні тести (xUnit, Release, тайм-аут 300 с)

| Запуск | Фільтр | Результат | Тривалість | Лог |
|---|---|---|---|---|
| run1 | `GpuTests` | 32/36 PASS, 4 failed (очікування тестів/читання спільного логу — виправлено) | 26,9 с | `.tmp-gpu01/test-run1.log` |
| run2 | `GpuTests` | **36/36 PASS**, 0 failed/skipped | 31,1 с | `.tmp-gpu01/test-run2.log` |
| run3 (регресія) | `GpuTests\|ConfigTests\|HelpTextTests\|ApiIntegrationTests\|MinimalChatTests\|KnowledgePackTests` | **61/61 PASS**, 0 failed/skipped | 1 м 56 с | `.tmp-gpu01/test-run3-regression.log` |

Тайм-аутів не було. Новий `tests/Nomad.Tests/GpuTests.cs` — 36 випадків (факти + `[Theory]`): детектор (Intel HD 4600 без вигадування; NVIDIA GT 710 дискретна з заявленою пам'яттю; невідома пам'ять → `UNKNOWN`, не 0; немає адаптерів → `NO_GPU` і CPU-only триває; нерозбірливий PnP ID → ID/архітектура `UNKNOWN`; невідомий PCI-пристрій → архітектура `UNKNOWN`, евристика виробника; виробник із таблиці за PCI ID; не-Windows → `NOT_SUPPORTED` без звернення до джерела; виняток джерела → `FAILED`-звіт; бібліотеки API — лише факти наявності; `ClassifyType` — евристика з `UNKNOWN` за неясності), модуль (кеш + журнал початок/кінець; виняток детектора ізольовано з `Warn`; `SaveReport` пише JSON у `GPU/Reports`; без кореня → null; `EffectiveMode=CPU` навіть при `AUTO`), команди (`/gpu info` — українською, без GPU-обчислень; підкоманди; `/help` у всіх мовах), інтеграція (`App_StartupDetection_…` — журнал кореня + `system_events`; `App_Status_ExposesGpuComponent_AsDisabledOptionalModule`), конфіг (типові значення безпечні/CPU-first; явні значення нормалізуються; 9 некоректних значень відхиляються).

### 3.3. Реальний запуск (ізольований корінь `.tmp-gpu01/real`, порт 8451)

Портативний `app/nomad.exe`, ізольований корінь із власними `config/nomad.json` і `data/nomad.db`, вивід — `.tmp-gpu01/real-cli-out.log`, exit code 0:

- Старт: «Корінь: …\.tmp-gpu01\real (Explicit)», схема v9, `LLM: NOT CONFIGURED` (у тестовому корені немає runtime/моделей — очікувано, CPU-only базовий режим працює).
- `/gpu info`: `DETECTED — виявлено графічних адаптерів: 1`, джерело `windows-registry:display-adapters`, тривалість **116 мс**; `[1] Intel(R) HD Graphics 4600`, виробник `Intel Corporation`, PCI `8086:0412`, тип `INTEGRATED` (`heuristic:vendor`), архітектура `Intel Haswell (Gen 7.5) — HD 4600` (`pci-id-table`), драйвер `20.19.15.4531` від `9-29-2016`, пам'ять (заявлена драйвером) `1.00 GB (1073741824 B)` (`HardwareInformation.MemorySize`), обчислювальні можливості `UNKNOWN`, примітка про спільну системну пам'ять інтегрованого GPU, запис реєстру `…\{4d36e968-…}\0000`; API-бібліотеки: `OPENCL — OpenCL.dll: PRESENT`, `VULKAN — vulkan-1.dll: PRESENT`, `CUDA — nvcuda.dll: ABSENT`; «Режим: налаштовано CPU; фактично CPU»; «Прискорення GPU: NOT_IMPLEMENTED…»; «NOMAD працює у CPU-only режимі; GPU не використовується для обчислень.»
- `/gpu status`: «Увімкнено: false», «Режим (конфігурація): CPU», «Фактичний режим: CPU», «Прискорення GPU: NOT_IMPLEMENTED», «CPU fallback: true», «Обладнання: DETECTED: 1 — Intel(R) HD Graphics 4600», «Бібліотеки API: OPENCL=PRESENT, VULKAN=PRESENT, CUDA=ABSENT».
- `/gpu report`: «Звіт про обладнання збережено: GPU/Reports/hardware-20261226-130742-334.json» — файл створено в ізольованому корені (JSON: `DetectionStatus=DETECTED`, `AccelerationImplemented=false`, `AccelerationStatus=NOT_IMPLEMENTED`, `DetectionDurationMs=116`, `GeneratedAt=2026-12-26T15:07:37.84+02:00`, `Platform=Windows 10.0.26300 (x64)`).
- Журнал `.tmp-gpu01/real/data/logs/nomad-20261226.log`: `[INFO] [gpu] Початок виявлення GPU.` (15:07:37.840), `[INFO] [gpu] Виявлення GPU завершено: DETECTED: 1 — Intel(R) HD Graphics 4600; тривалість 116 мс.`, `[INFO] [gpu] Звіт про обладнання збережено: GPU/Reports/hardware-20261226-130742-334.json.`
- `/status` у цьому ж корені (попередній прогін тієї ж сесії): компонент `gpu: DISABLED — NOMAD GPU ENGINE (GPU-01): лише виявлення обладнання; прискорення GPU не реалізовано — обчислення на CPU. Режим: налаштовано CPU, фактично CPU; виявлення: DETECTED: 1 — Intel(R) HD Graphics 4600; бібліотеки API: OPENCL=PRESENT, VULKAN=PRESENT, CUDA=ABSENT.`
- Після завершення: процесів `nomad` — 0, порт 8451 вільний.

### 3.4. Робочий корінь і портативність

- `data/nomad.db` — 2 379 776 Б, SHA-256 `b00fe691abc11378…` — **без змін** (= PRE); `config/nomad.local.json` — 362 Б, `fbfeb2b78298fc34…` — **без змін** (= PRE).
- `config/nomad.json` — 3456 Б, `eeca6003cd9c4634…`: єдина зміна — додана секція `gpuEngine` з типовими значеннями (diff з PRE-копією `.tmp-gpu01/pre/nomad.json` — лише додавання).
- `app/` — 356 файлів, 123 659 400 Б, self-contained win-x64 Release; конфігів/БД/логів у `app/` немає.
- Ізольований тестовий корінь `.tmp-gpu01/real` не видалявся — прибрати після приймання власником (BL-78).
- `.NET SDK 10.0.405` встановлено в `C:\Users\bombu\.dotnet\` як **лише інструмент розробки** (портативна поставка `app/` SDK не потребує).

## 4. Змінені файли

- `src/Nomad.Chat/Gpu/GpuContracts.cs`, `GpuDetector.cs`, `GpuTexts.cs`, `GpuModule.cs` (нові)
- `src/Nomad.Core/Configuration/NomadConfig.cs` (секція `gpuEngine`, нормалізація, валідація)
- `config/nomad.json` (додано `gpuEngine`)
- `src/Nomad.Chat/ChatService.cs`, `src/Nomad.Chat/ChatTexts.cs`
- `src/Nomad.Api/NomadApplication.cs`, `src/Nomad.Api/SystemStatusService.cs`
- `tests/Nomad.Tests/GpuTests.cs` (новий, 36 випадків)
- `GPU/INFO.md`, `GPU/{Backends,Profiles,Benchmarks,Cache,Reports}/.gitkeep` (нові)
- `app/` (перепубліковано self-contained)
- `docs/GPU-01.md` (новий), `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`

## 5. Фінальний звіт NEQCS

- **IMPLEMENTED:** GPU-01 Hardware Detection — виявлення графічних адаптерів (Windows: реєстр дисплейних адаптерів), виробник, назва, PCI Vendor/Device ID, тип (евристика з `TypeSource`), архітектура (локальна таблиця PCI ID, інакше `UNKNOWN`), драйвер (версія/дата), заявлена драйвером пам'ять (`REPORTED`/`UNKNOWN` + джерело), наявність бібліотек API (`PRESENT`/`ABSENT`, лише факт файлу), звіт `GpuHardwareReport`, команди `/gpu info|status|detect|report|help`, секція конфігу `gpuEngine` (типово вимкнено, `CPU`), компонент `gpu` у `/status`, автоматичне виявлення на старті з кешем, журналювання `[gpu]` і `system_events` (`kind=gpu`), каталог `GPU/` з `INFO.md`. Прискорення GPU — `NOT_IMPLEMENTED`; фактичний режим — завжди `CPU`; GPU-02+ не реалізовувалися.
- **TESTED:** Release build 0/0; xUnit `GpuTests` 36/36 PASS; цільова регресія 61/61 PASS; реальний запуск портативного `app/nomad.exe` в ізольованому корені: `/gpu info` (DETECTED, Intel HD Graphics 4600, PCI 8086:0412, драйвер 20.19.15.4531, 1.00 GB заявленої пам'яті, `OPENCL=PRESENT`, `VULKAN=PRESENT`, `CUDA=ABSENT`, режим CPU, прискорення `NOT_IMPLEMENTED`), `/gpu status`, `/gpu report` (JSON у `GPU/Reports/`), журнал `[gpu]`; `/status` показує компонент `gpu` як `DISABLED` (опціональний модуль).
- **TEST RUNS:** 3 цільові xUnit-прогони (`test-run1.log` 32/36, `test-run2.log` 36/36, `test-run3-regression.log` 61/61), 2 збірки Release (повна 15,91 с і контрольна 4,64 с, обидві 0/0), 1 публікація `app/` (356 файлів, 123 659 400 Б), 1 реальний прогін CLI в ізольованому корені (exit 0). Повний набір тестів не перезапускався — NEQCS: цільові прогони (нові тести + дотичні набори), без надлишкових повних регресій.
- **TIMEOUTS:** 0 (усі прогони в межах 300 с; найдовший — 1 м 56 с; реальний запуск — секунди).
- **FIXED:** (1) 2 тести очікували українську мову при ASCII-аргументах у режимі `Auto` — `GpuCommand` тепер бере `UiLanguage` для порожніх/ASCII-аргументів; (2) тест читав журнал, відкритий застосунком (`IOException`) — додано `ReadShared` (`FileShare.ReadWrite | Delete`); (3) тест очікував `EffectiveMode="CPU-only"` замість фактичного `"CPU"` — очікування виправлено; (4) CA1416 попередження збірки — `[SupportedOSPlatform("windows")]`. Усі 4 — дефекти нових тестів/збірки цього етапу, не продукту попередніх етапів. Дефектів продукту за міні-завданням не знайдено.
- **DEFERRED:** GPU-02…GPU-10 (backend, сумісність, offloading, benchmark, профілі, планувальник, memory manager, fallback) — згідно з §23 специфікації до приймання GPU-01 і окремого рішення власника; перевірка реальних обчислювальних можливостей (`ComputeStatus="UNKNOWN"`); драйвери/бібліотеки не встановлювалися й не завантажувалися; прибирання `.tmp-gpu01` — після приймання (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (відкриті BL-81/BL-67/BL-78/BL-84…BL-86 не є малими дефектами коду цього обсягу).
- **RESOURCE STATUS:** машина — Windows 10.0.26300 x64, Intel(R) HD Graphics 4600 (iGPU, 8086:0412, драйвер 20.19.15.4531 від 2016-09-29, заявлена пам'ять 1 073 741 824 Б), ~7,8 ГБ RAM, 4 логічних ядра; виявлення — 116 мс, без адмінправ, без мережі, без встановлення драйверів; усі дані — в корені NOMAD (`app/` 356 файлів, 123 659 400 Б; `GPU/`; `.tmp-gpu01/`); робочі `data/nomad.db` і `config/nomad.local.json` не змінювалися.
- **FINAL STATUS:** **IMPLEMENTED / READY FOR ACCEPTANCE** (не `ACCEPTED`; рішення за власником NOMAD). Наступний етап (GPU-02+) не розпочинався.
