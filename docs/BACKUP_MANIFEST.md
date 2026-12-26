# BACKUP_MANIFEST — резервна копія старого NOMAD AI

**Завдання:** NOMAD TRANSITION-01 · LEGACY PRESERVATION & MIGRATION ASSESSMENT
**Статус:** створено, перевірено, пробне відновлення успішне (1 цикл перевірки; 2-й не знадобився)

---

## 1. Основні дані

| Поле | Значення |
|---|---|
| Розташування оригіналу | `D:\NOMAD AI CHAT\NOMAD AI\` (22 165 файлів, 6,58 ГБ, версія 2.4.0) |
| Розташування резервної копії | `D:\NOMAD AI CHAT\BACKUPS\TRANSITION-01\` |
| Назва архіву | `NOMAD_AI_LEGACY_BACKUP_20261217-2330.zip` |
| Дата створення | 2026-12-17 23:30 (EET, UTC+2) / 21:30:05 UTC |
| Формат | ZIP (DEFLATE, UTF-8 імена), 64-bit |
| Кількість файлів в архіві | **2 056** файлів + 577 записів каталогів |
| Розмір архіву | **17 218 264 байт** (17,22 МБ / 16,42 MiB) |
| Розмір вмісту до стиснення | 48 797 897 байт (48,80 МБ) |
| SHA-256 архіву | `13cdebea1178397f2caa96d3e6fa319686dc4e559b3cf7869279160eeb9be719` |
| Контрольні суми | `D:\NOMAD AI CHAT\BACKUPS\TRANSITION-01\SHA256SUMS.txt` |
| Маніфест складу (SHA-256/розмір/шлях кожного файлу) | `ARCHIVE_MANIFEST_20261217-2330.tsv` (2 056 рядків) |
| Метадані операції | `BACKUP_META_20261217-2330.json` |
| Зліпок оригіналу до/після | `ORIGINAL_FINGERPRINT_BEFORE_20261217-2330.json` + перевірка в `VERIFY_RESULT_20261217-2330.json` |
| Наявні резервні копії | Не перезаписувалися: архів створено з `x` (ексклюзивно); наявний `D:\NOMAD AI CHAT\NOMAD.zip` (170 630 Б, лише специфікації/документи) не змінювався |

### Вміст `D:\NOMAD AI CHAT\BACKUPS\TRANSITION-01\`

| Файл | Призначення |
|---|---|
| `NOMAD_AI_LEGACY_BACKUP_20261217-2330.zip` | резервний архів старого NOMAD AI |
| `SHA256SUMS.txt` | SHA-256 архіву (формат `sha256sum`: `<hash>  <файл>`) |
| `ARCHIVE_MANIFEST_20261217-2330.tsv` | повний маніфест складу архіву: `sha256<TAB>size<TAB>path` |
| `BACKUP_META_20261217-2330.json` | метадані створення, правила включення/виключення |
| `ORIGINAL_FINGERPRINT_BEFORE_20261217-2330.json` | зліпок оригіналу до операції (розмір + mtime_ns для 22 165 файлів) |
| `VERIFY_RESULT_20261217-2330.json` | машинний результат перевірки |

---

## 2. Що включено в архів (2 056 файлів, 48,80 МБ)

| Категорія | Файлів | Розмір | Примітка |
|---|---:|---:|---|
| Вихідний код `src/` (без `bin/`, `obj/`) | ~150 | ~2,5 МБ | `Nomad.App`, `Nomad.Core`, `Nomad.Engines` — усі `.cs`, `.csproj`, `appsettings*.json` |
| Тести `tests/Nomad.Tests/` (без `bin/`, `obj/`) | 39 | 0,52 МБ | 37 файлів тестів + `.csproj` + супутні |
| `web/` | 7 | 0,09 МБ | PWA-клієнт |
| `docs/` | 39 | 0,93 МБ | користувацька документація, архітектура, `specs/`, `identity/`, `development-governance/` |
| `reports/` | 889 | 27,19 МБ | звіти/аудити/снапшоти (історія проєкту) |
| `data/` (робочі дані, без виключень) | 884 | 14,32 МБ | `nomad.db`, `logs/`, `wiki/`, `faq/`, `knowledge/`, `memory/`, `features/`, `environment/`, `integrity/`, `profiles/`, `backups/` (зокрема 13 `.nomadbak`), `trash/`, `workspace/` (без `.tmp-build`) |
| Корінь проєкту | 30 | 3,42 МБ | `README.md`, `INFO.md`, `STATUS.md`, `CHANGELOG.md`, `BACKLOG.md`, `DEVELOPMENT_LOG.md`, `NOMAD_SPECIFICATION.md`, `NOMAD_FEATURES.md`, `NOMAD_ACTIVITY_LOG.jsonl` (2,77 МБ), `AUDIT_*.md`, `VERSION.txt`, `Directory.Build.props`, `Nomad.slnx`, `nomad.root`, `nomad.identity.json`, `.gitignore`, `Start*`, `start*.sh`, `NOMAD-LOG.ps1` |
| `config/` | 4 | 0,01 МБ | `nomad.json`, `INFO.md`, `client-models.txt`, `local/development-environment.json` (без `nomad.local.json`) |
| `governance/` | 7 | 0,02 МБ | `owner.json`, `contributors.json`, `decisions.jsonl`, `builds.jsonl`, `environments.json`, `manifests/` |
| `tools/` | 11 | 0,10 МБ | `build-portable.ps1/.sh`, `models-probe.ps1`, `copy-client-models.ps1`, `test-*.ps1`, `verify-package-config.ps1`, `windows-ocr.ps1`, `INFO.md`, `prerequisites/dependencies.json` |
| `engines/INFO.md`, `models/INFO.md` | 2 | <0,01 МБ | паспорти каталогів (самі бінарники/ваги — зовнішні) |
| `.opencode/` | 2 | <0,01 МБ | dev-конфіг стороннього агента (не компонент NOMAD; лише для повноти структури) |

Увесь вміст відповідає оригіналу побайтово: для кожного файлу обчислено SHA-256 і
записано в `ARCHIVE_MANIFEST_*.tsv`; архів містить повну структуру каталогів.

---

## 3. Що виключено та чому

### 3.1 Секрети та облікові дані (обов'язкове виключення за §2.2)

| Виключено | Розмір | Причина |
|---|---:|---|
| `config/nomad.local.json` | 4 024 Б | машинний overlay з активними 48-hex `api.authToken` і `api.adminToken` (секрети); також містить машинно-залежний шлях моделей |
| `data/security/backup-key.dat`, `data/security/backup-key.initialized` | 470 Б + 92 Б | 256-бітний ключ шифрування бекапів (DPAPI/0600) — активний секрет |

Факт виключення зафіксовано в `BACKUP_META_*.json` і перевірено: у архіві **немає** жодного запису з цими шляхами.
Наслідок: 13 файлів `data/backups/*.nomadbak` включені як зашифровані контейнери, але без ключа з `data/security/` вони не відкриваються з одного лише архіву — ключ залишається в оригіналі. Нові бекапи в NOMAD 2.1 мають використовувати переносимий механізм.

### 3.2 Великі сторонні залежності / артефакти збірки (не є вихідним кодом)

| Виключено | Файлів | Розмір | Причина / де знаходиться |
|---|---:|---:|---|
| `dist/` (`NOMAD-win-x64/`, `NOMAD-linux-x64/`, обидва `.zip`) | 12 176 | 4 263,53 МБ | готові portable-пакети — артефакти збірки; перезбираються `tools/build-portable.*`; не включено |
| `tools/prerequisites/` (`dotnet/`, `dotnet-sdk-10.0.405-win-x64.zip`, `vc_redist.x64.exe`) | 5 580 | 1 141,41 МБ | сторонні передумови збірки (portable .NET SDK 10.0.405, VC++ redist); залишаються в оригіналі; у новому проєкті — за новою матрицею сумісності |
| `src/**/bin`, `src/**/obj`, `tests/**/bin`, `tests/**/obj` | 1 366 | 604,53 МБ | артефакти компіляції/відновлення пакетів; відтворюються `dotnet build` |
| `engines/llama.cpp/b11081-vulkan/`, `engines/transcribe.cpp/v0.5.2/`, `engines/ffmpeg/` | 83 | 259,89 МБ | сторонні бінарники рушіїв; фізично в оригіналі (`engines/...`), не вихідний код; версії зафіксовано нижче |
| `data/workspace/.tmp-build/` | 781 | 168,03 МБ | тимчасова тека збірки/тестів |
| `data/remediation/` (`r01-root`: копія рушія, профілів, бекапів) | 120 | 92,83 МБ | ремонтні копії/снапшоти, не архітектура |

Разом виключено без секретів: **20 106 файлів / 6 530,22 МБ**; разом з секретами — 20 109 файлів.

### 3.3 Відсутні в оригіналі / зовнішні залежності

| Що | Стан | Розташування та спосіб підключення |
|---|---|---|
| Git-історія | **відсутня** (каталогу `.git` немає) | Історія змін — лише в `DEVELOPMENT_LOG.md`, `CHANGELOG.md`, `NOMAD_ACTIVITY_LOG.jsonl`, `reports/`, `governance/` (усе в архіві) |
| Моделі GGUF | фізично поза проєктом | `D:\AI Model\` (~25 GGUF: Qwen3.5-0.8B/2B/4B/9B, Qwen3-1.7B, gemma-4-E2B/E4B/12B, LFM2.5-VL, Janus-Pro-1B, `Voice/`, `blobs/` тощо). У старому конфігу підключалися через `models.directories` (`config/nomad.json` — `["models"]`; `nomad.local.json` — `["models","../AI MODEL"]` — шлях не відповідає фактичному). У пакет/архів не входять; автозавантаження за 2.1 — лише за згодою |
| Рушій llama.cpp | фізично в `engines/llama.cpp/b11081-vulkan/` (не включено) | Windows-бінарники `llama-server.exe` + DLL (Vulkan/CPU), build 11081; підключається через `config.engines.llamaCpp` (`port 8421`, `maxGpuLayers 0`) |
| Рушій transcribe.cpp | фізично в `engines/transcribe.cpp/v0.5.2/` (не включено) | ASR-бібліотека v0.5.2; `config.engines.transcribe.searchPaths` |
| ffmpeg | фізично в `engines/ffmpeg/bin/ffmpeg.exe` (не включено) | `config.engines.ffmpegPath` |
| .NET SDK 10.0.405 | фізично в `tools/prerequisites/dotnet/` (не включено) | Потрібен для збірки/`Start-Dev`; для готового пакета не потрібен (self-contained) |
| NuGet-пакети | відновлюються з мережі | `Nomad.Core`: DocumentFormat.OpenXml 3.5.1, Microsoft.Data.Sqlite 11.0.0, PdfPig 0.1.16, SharpCompress 0.50.12, System.Text.Encoding.CodePages 11.0.0; `Nomad.App`: Spectre.Console 0.57.2; тести: xunit 2.9.3, xunit.runner.visualstudio 3.1.4, Microsoft.NET.Test.Sdk 17.14.1, coverlet.collector 6.0.4 |

---

## 4. Контроль цілісності (цикл 1)

| Перевірка | Метод | Результат |
|---|---|---|
| Архів відкривається | `zipfile.ZipFile(...)` | **OK** (2 633 записи: 2 056 файлів + 577 каталогів) |
| Помилки цілісності (CRC) | `ZipFile.testzip()` по всіх записах | **OK** — жодного пошкодженого запису (`null`) |
| SHA-256 архіву | повторно обчислено після створення | **Збігається:** `13cdebea1178397f2caa96d3e6fa319686dc4e559b3cf7869279160eeb9be719` |
| Маніфест ↔ архів | 2 056 записів маніфесту vs 2 056 файлів архіву | **OK**: відсутніх 0, зайвих 0 |
| Секрети в архіві | пошук `config/nomad.local.json`, `data/security/*` | **OK**: не знайдено |
| Оригінал не змінився | порівняння зліпка (розмір + `mtime_ns`) 22 165 файлів до і після | **OK**: 22 165 → 22 165 файлів, змінено 0, додано 0 |

## 5. Пробне відновлення (цикл 1)

| Крок | Результат |
|---|---|
| Розпакування в окремий тимчасовий каталог | `C:\Users\bombu\WorkBuddy AI\2026-12-17-23-22-26\_restore_test\` — **успішно** (8,31 с) |
| Кількість відновлених файлів | **2 056** (відповідає маніфесту) |
| Побайтова перевірка SHA-256 кожного відновленого файлу | **0 розбіжностей**, 0 відсутніх, 0 зайвих |
| Структура каталогів | відновлена (577 каталогів, включно з порожніми службовими теками) |
| Прибирання тимчасового каталогу | виконано після перевірки; оригінал і архів не зачіпалися |
| Підсумок | **PASS** — архів придатний до відновлення |

**Цикл 2:** не проводився — проблем не виявлено.

---

## 6. Відтворення перевірки вручну

```powershell
cd "D:\NOMAD AI CHAT\BACKUPS\TRANSITION-01"
# 1) SHA-256 архіву
Get-FileHash .\NOMAD_AI_LEGACY_BACKUP_20261217-2330.zip -Algorithm SHA256
# 2) Розпакувати в окрему теку (не в оригінал!)
Expand-Archive .\NOMAD_AI_LEGACY_BACKUP_20261217-2330.zip -DestinationPath .\_restore_check
# 3) Звірити файли з маніфестом (sha256/size/path) — див. ARCHIVE_MANIFEST_20261217-2330.tsv
```

> Архів є резервною копією **вихідного коду, структури, конфігурацій, документації,
> даних, тестів і журналів**. Для повного запуску старого NOMAD на новому ПК додатково
> потрібні зовнішні ресурси з §3.3 (моделі, рушії, .NET SDK/пакети) і ключ із
> `data/security/` (свідомо не включений).
