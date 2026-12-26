# NOMAD GPU ENGINE — GPU/

Каталог підсистеми **NOMAD AI GPU ENGINE (NGE)** — опціонального прискорювача NOMAD AI.
CPU-only залишається обов'язковим режимом: відсутність GPU, драйвера або backend не блокує NOMAD.

## Поточний стан

- **GPU-01 — Hardware Detection:** IMPLEMENTED, **ACCEPTED** власником (2026-12-26).
- **GPU-02 — Backend Discovery:** IMPLEMENTED, **ACCEPTED** власником (2026-12-26).
- **GPU-03 — CPU-GPU Execution Mode:** IMPLEMENTED / READY FOR ACCEPTANCE (очікує рішення власника).

Реалізовано (GPU-01–GPU-03):

- виявлення графічних адаптерів (Windows: реєстр, ключ класу дисплейних адаптерів `{4d36e968-…}`);
- виробник, назва, PCI Vendor/Device ID, тип (евристика), архітектура (локальна таблиця PCI ID), драйвер, заявлена драйвером пам'ять;
- **GPU-02:** виявлення backend (CPU, OpenCL, Vulkan, CUDA, SYCL), перевірка API (факти файлу/реєстру + реальне опитування API: OpenCL — платформи/пристрої; Vulkan — версія loader, розширення instance, фізичні пристрої; CUDA — `nvcuda.dll`/cuInit, якщо драйвер NVIDIA є), статуси підтримки (8 статусів ТЗ §6.6), локальна матриця сумісності backend × операція, Backend Manager (виявлення, вибір, ініціалізація CPU, завершення), `/gpu backends`, `/gpu detect` (повторне виявлення + перевірка backend);
- **GPU-03:** режими `CPU`, `CPU-GPU`, `GPU`, `AUTO` (типово `CPU`); єдиний інтерфейс виконання (план `GpuExecutionPlan` → обробник `IGpuExecutionHandler` → результат `GpuExecutionResult`); планувальник (`GpuExecutionPlanner`: вибір режиму/backend/пристрою, параметри запуску, причина fallback/відхилення); Fallback Manager (планований fallback і fallback під час виконання за помилки/винятку/тайм-ауту GPU-обробника, лише коли операція безпечна на CPU і `cpuFallback=true`); тайм-аут GPU-обробника (`operationTimeoutMs`); `/gpu mode [cpu|cpu-gpu|gpu|auto]` (явна зміна режиму з збереженням у `config/nomad.local.json`, `gpuEngine.mode`); `/gpu exec [операція]` (діагностичне виконання через єдиний інтерфейс із CPU-обробником; LLM не запускається); поля режиму/причини/обробників у `/gpu status` і `/status`;
- звіт про обладнання: `/gpu info`; матриця: `GPU/Cache/compatibility-matrix.json`; звіт: `/gpu report` → `GPU/Reports/hardware-<UTC>.json`.

**Не реалізовано (свідомо):** виконання обчислень на GPU, GPU offloading LLM, benchmark, планувальник навантаження, memory manager, завантаження GPU backend. Усе це — наступні етапи GPU-04…GPU-10.
Прискорення GPU має статус `NOT_IMPLEMENTED`; фактичний режим обчислення — `CPU` (або `NONE`, якщо план відхилено через `cpuFallback=false`); GPU-обробники виконання не зареєстровані; вибраний backend — `CPU`.

## Структура

| Каталог | Призначення | Стан |
|---|---|---|
| `Backends/` | Майбутні backend-компоненти (OpenCL/Vulkan/CUDA/SYCL) | порожній (GPU-04+) |
| `Profiles/` | Профілі обладнання (GPU-05/06) | порожній |
| `Benchmarks/` | Результати benchmark (GPU-05) | порожній |
| `Cache/` | Кеш модуля; `compatibility-matrix.json` — локальна матриця сумісності (GPU-02) | робочий |
| `Reports/` | Звіти про обладнання: `hardware-<UTC>.json` (створює `/gpu report`) | робочий |

## Конфігурація

Секція `gpuEngine` у `config/nomad.json` (типово): `enabled=false`, `mode="CPU"`, `preferredBackend="AUTO"`,
`cpuFallback=true`, `benchmarkEnabled=true`, `benchmarkOnStartup=false`, `allowExperimental=false`,
`gpuLayers="AUTO"`, `maxConcurrentOperations=1`, тайм-аути `detectTimeoutMs`, `initTimeoutMs`,
`benchmarkTimeoutMs`, `operationTimeoutMs`, `processStopTimeoutMs`.
Виявлення обладнання (`/gpu info`) доступне завжди, навіть якщо `enabled=false`: це читання даних ОС без обчислень на GPU.
Перевірка backend (`/gpu backends`) виконується на вимогу (перший виклик у процесі або `/gpu detect`); вона лише читає дані API/реєстру/файлів і не виконує обчислень.
**GPU-03:** `/gpu mode <режим>` — явна зміна власником `gpuEngine.mode`; зберігається в локальний overlay `config/nomad.local.json` (базовий `config/nomad.json` не змінюється; інші параметри, зокрема `enabled`, не змінюються). Причини fallback/відхилення: `DISABLED`, `NO_GPU_BACKEND`, `OPERATION_UNSUPPORTED`, `EXPERIMENTAL_NOT_ALLOWED`, `BACKEND_CHECK_PENDING`, `GPU_HANDLER_MISSING`, `GPU_EXECUTION_FAILED`, `CPU_FALLBACK_DISABLED`, `PREFERRED_CPU`, `OPERATION_NOT_ON_CPU`, `AUTO_CPU`.

## Журналювання

Кореневий журнал `data/logs/nomad-*.log` (джерело `[gpu]`) і таблиця `system_events` (`kind="gpu"`, `source="gpu-engine"`):
початок/завершення виявлення, результат, збереження звіту, початок/завершення перевірки backend, статуси backend, вибір backend, ініціалізація CPU backend, збереження матриці; **GPU-03:** зміна режиму власником (з фактом збереження), початок/завершення виконання операції (режим, backend, пристрій, параметри запуску, статус, спроби, тривалість), fallback на CPU з кодом і причиною, відхилення планом, помилки обробників. Помилки не блокують NOMAD.

Документація етапів: `docs/GPU-01.md`, `docs/GPU-02.md`, `docs/GPU-03.md`. Специфікація: `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md`.
