# NOMAD AI GPU ENGINE — GPU-07: Legacy GPU Support

**Дата:** 2026-12-27  
**Етап:** GPU-07 — дослідження та підтримка старого обладнання (ТЗ §3.1, §3.2, §17 GPU-07)  
**Статус:** **ACCEPTED власником** (2026-12-27; критичних зауважень немає). BL-102, BL-101 і BL-100 залишаються відкритими некритичними пунктами.

> **Приймання власником (2026-12-27):** «Я не бачу підстав вимагати додаткових аудитів або повторних повних тестових прогонів. Представленого обсягу перевірок достатньо для рішення щодо цього етапу. Приймаю GPU-07 зі збереженням BL-102, BL-101 і BL-100 у відкритому backlog. Коміт e3c4eeb уже знаходиться в origin/main, тому окремого перенесення змін не потрібно. Розпочинаємо GPU-08.» BL-102/BL-101/BL-100 залишено відкритими; розпочато GPU-08 (Knowledge & Vector Computing).

## Обсяг етапу

ТЗ §17 GPU-07: окремо дослідити Intel HD 2000–4600, Intel HD 510–630, Intel UHD 710, NVIDIA GT 440/520, GTX 550/650/750, GT 710/1030;
для кожного покоління визначити реальну підтримку; якщо підтримка неможлива — задокументувати причину; не витрачати необмежений час
на примусове забезпечення сумісності. Обчислень на GPU етап не додає: нових GPU-обробників, benchmark чи LLM-запусків немає.

## Реалізація

- **`GpuLegacyCatalog`** (`src/Nomad.Chat/Gpu/GpuLegacy.cs`) — статичний каталог 11 цільових поколінь (ТЗ §3.1/§3.2) з офіційними API
  виробника (OpenCL/Vulkan/CUDA), очікуваним шляхом LLM, вердиктом, задокументованою причиною, PCI ID (лише перевірені) та
  шаблонами назв із межами слова (`HD Graphics 500` не збігається з `HD Graphics 5000`). Джерела — в `Evidence`.
- **`GpuLegacyAssessor`** — чиста оцінка виявлених пристроїв за фактичною перевіркою API (GPU-02) і наявністю сумісного GPU-runtime
  llama.cpp (GPU-04/06). Вирішальні вимоги: **Vulkan ≥ 1.2** для `ggml-vulkan`, **CUDA compute ≥ 5.0** для сучасних збірок `ggml-cuda`;
  OpenCL LLM-backend у llama.cpp відсутній. Вердикти: `CONFIRMED` (лише за реального виміру NOMAD), `POSSIBLE`, `NEEDS_RUNTIME`,
  `UNSUPPORTED`, `UNVERIFIED`; коди причин: `VULKAN_CONFIRMED`, `VULKAN_PATH`, `CUDA_PATH`, `GPU_RUNTIME_MISSING`, `VULKAN_TOO_OLD`,
  `CUDA_TOO_OLD`, `NO_LLM_PATH`, `BACKEND_CHECK_PENDING`, `NOT_IN_CATALOG`.
- **`GpuModule.GetLegacyReport()` / `SaveLegacyReport()`** — оцінка без зміни конфігурації й без запуску процесів; журнал `[gpu]` і
  `system_events` (`kind="gpu"`, `source="legacy"`); JSON-звіт `GPU/Reports/legacy-<UTC>.json`.
- **Команда `/gpu legacy [report]`** — текстовий звіт (uk/ru/en) із вердиктом для виявлених пристроїв і довідником цільових поколінь;
  `report` зберігає JSON. Оновлено `/gpu help`, `/gpu status` і компонент `gpu` у `/status` (GPU-01–07).

## Дослідження: підсумкова матриця

| Покоління | Архітектура | OpenCL | Vulkan | CUDA | Шлях LLM | Вердикт | Причина |
|---|---|---|---|---|---|---|---|
| Intel HD 2000/3000 | Sandy Bridge (Gen 6) | N/A | N/A | — | NONE | UNSUPPORTED | немає жодного обчислювального API |
| Intel HD 2500/4000 | Ivy Bridge (Gen 7) | 1.2 | N/A | — | NONE | UNSUPPORTED | лише OpenCL 1.2, немає Vulkan ≥ 1.2 і LLM-runtime для OpenCL |
| Intel HD 4200–4600 / Iris 5100–5200 | Haswell (Gen 7.5) | 1.2 | N/A | — | NONE | UNSUPPORTED | офіційно Vulkan N/A (Haswell без Vulkan-драйвера Intel для Windows); підтверджено перевіркою API на цьому ПК |
| Intel HD 500–630 / UHD 600–630 | Skylake/Kaby/Coffee (Gen 9/9.5) | 1.2–2.1 | 1.3 | — | VULKAN | POSSIBLE | API відповідає ggml-vulkan; у NOMAD не тестувалося; старі драйвери можуть дати Vulkan < 1.2 |
| Intel UHD 710 | Alder Lake (Gen 12) | 3.0 | 1.3 | — | VULKAN | POSSIBLE | API відповідає; 16 EU, спільна RAM — вигода сумнівна, потрібен benchmark |
| NVIDIA GT 440 / GT 520 | Fermi, compute 2.1 | 1.1 | N/A | 2.1 (не підтримується) | NONE | UNSUPPORTED | Fermi без Vulkan; CUDA 2.1 прибрано (CUDA 9); OpenCL 1.1 без LLM-runtime |
| NVIDIA GTX 550 Ti | Fermi, compute 2.1 | 1.1 | N/A | 2.1 (не підтримується) | NONE | UNSUPPORTED | те саме, що GT 440/520 |
| NVIDIA GTX 650 / 650 Ti | Kepler, compute 3.0 | 3.0 | 1.2 (драйвер 470+) | 3.0 (не підтримується) | VULKAN | POSSIBLE | Vulkan 1.2 за драйвера 470+; CUDA 3.0 прибрано в CUDA 12; VRAM 1–2 GB |
| NVIDIA GTX 750 / 750 Ti | Maxwell, compute 5.0 | 3.0 | 1.2/1.3 | 5.0 (CUDA 12.x) | VULKAN+CUDA | POSSIBLE | Vulkan і CUDA 12.x; CUDA 13 прибрав Maxwell; VRAM 1–2 GB |
| NVIDIA GT 710 | Kepler GK208, compute 3.5 | 3.0 | 1.2 | 3.5 (не підтримується) | VULKAN | **CONFIRMED** | реальний вимір GPU-06: 24/24 шари, 599.8 MB VRAM, 5.8 tok/s проти 25.8 tok/s на CPU → AUTO обирає CPU |
| NVIDIA GT 1030 | Pascal GP108, compute 6.1 | 3.0 | 1.3 | 6.1 (CUDA 12.x) | VULKAN+CUDA | POSSIBLE | Vulkan/CUDA 12.x; CUDA 13 прибрав Pascal; VRAM 2 GB |

Джерела: Intel «Supported APIs for Intel Graphics» (Article 000005524, оновлено 23.10.2025) — офіційна таблиця OpenCL/Vulkan за поколіннями;
вимога Vulkan 1.2 у `ggml-vulkan`; CUDA Toolkit (CUDA 12.0 прибрав Kepler, CUDA 13.0 — Maxwell/Pascal/Volta; Fermi — CUDA 9);
реальний вимір NOMAD у `docs/GPU-06.md` (GT 710). Наявність API сама по собі не є підтвердженням підтримки (ТЗ §6.2, §19).

## Перевірки

- Release build: **PASS**, 0 попереджень, 0 помилок.
- Цільові xUnit: **201/201 PASS** (`FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests`, 1 м 2 с, тайм-аут 300 с не перевищено);
  з них новий `GpuLegacyTests` — 42 випадки (каталог, зіставлення PCI/назва, пороги Vulkan/CUDA, усі вердикти, тексти, модуль, команда).
- Реальний запуск `app/nomad.exe --root .tmp-gpu07/real` (ізольований корінь, порт 8457, `gpuEngine.enabled=true`, `mode=AUTO` у
  `config/nomad.local.json`; `engines/llama.cpp` — junction на робочий каталог):
  - обладнання: **Intel(R) HD Graphics 4600** (8086:0412), драйвер 20.19.15.4531;
  - перевірка API: `OPENCL=AVAILABLE` (OpenCL 1.2, 20 compute units, 1.59 GB), `VULKAN=NO_DRIVER` (loader 1.3.300.0, ICD не зареєстровано,
    `VK_ERROR_INCOMPATIBLE_DRIVER`), `CUDA=NO_DRIVER` (`nvcuda.dll` відсутня), `SYCL=NO_BACKEND`;
  - GPU-runtime llama.cpp: знайдено `VULKAN` (`engines/llama.cpp/windows-vulkan`);
  - `/gpu legacy` → сімейство «Intel HD Graphics 4200–4600 / Iris 5100–5200» (збіг `pci-id`), шлях LLM `NONE`, вердикт
    **`UNSUPPORTED (NO_LLM_PATH)`** з задокументованою причиною; довідник 11 поколінь відображено;
  - `/gpu legacy report` → `GPU/Reports/legacy-20261227-210019-249.json` (17 921 Б; 1 пристрій, 11 сімейств, `BackendsChecked=true`);
  - журнал `[gpu] GPU-07: оцінка legacy-підтримки: Intel(R) HD Graphics 4600 → UNSUPPORTED (NO_LLM_PATH); GPU-runtime llama.cpp: VULKAN.`;
    `system_events`: `kind=gpu, source=legacy` (2 події оцінки + подія збереження);
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json`
    основного кореня без змін (SHA-256 до/після збігаються); `app/` перепубліковано.

## Обмеження та невирішене

- **BL-102 (нове, некритично):** вердикти `POSSIBLE` для Intel HD 510–630, UHD 710, GTX 650/750, GT 1030 — документальні (за офіційними
  таблицями API та вимогами llama.cpp); на реальному обладнанні цих поколінь NOMAD не тестувався. `CONFIRMED` має лише GT 710 (GPU-06).
- У цій сесії реєстр Windows повернув лише Intel HD Graphics 4600 (GT 710 / Radeon Vega 3, згадані в журналах GPU-04/06, не виявлені);
  тому реальний вимір GT 710 у GPU-07 не повторювався, запис каталогу спирається на збережений вимір GPU-06.
- Linux-шлях для Haswell (Mesa ANV Vulkan) не перевірявся; каталог це явно зазначає.
- Примусове забезпечення сумісності (власні OpenCL/CUDA-рушії, старі тулкіти) свідомо не виконувалося (ТЗ §17, §20).
- **BL-101** (реальний OOM/аварійний fallback GPU-процесу) і **BL-100** (обмеження benchmark) залишаються відкритими некритичними пунктами;
  у межах GPU-07 не виправлялися (немає Vulkan-придатного GPU у цій сесії / рішення власника).

## Міні-завдання (попередні некритичні дефекти)

`NO APPLICABLE DEFECTS` у межах GPU-07: BL-101 потребує реального GPU-збою (у цій сесії немає Vulkan-придатного GPU), BL-100 —
задокументоване обмеження benchmark (рішення власника — залишити відкритим), BL-78 — тимчасові корені `.tmp-gpu0x` збережено до приймання.

## ENGINEERING EXECUTION, TESTING & ERROR HANDLING POLICY

Виконання відповідає NEQCS: один підетап; цільові перевірки в межах ліміту (1 build, 1 прогін xUnit, 1 реальний CLI-запуск, 0 TIMEOUT);
оцінка legacy-підтримки не виконує обчислень на GPU, не змінює конфігурацію й не блокує NOMAD — за будь-якого вердикту CPU-only доступний;
`ACCEPTED` не виставляється виконавцем.
