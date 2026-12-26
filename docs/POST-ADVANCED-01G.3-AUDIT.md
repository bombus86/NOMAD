# POST-ADVANCED-01G.3 — функціональний аудит

Дата завершення: 2026-12-25T15:53:48+02:00

## Підсумок

Основний сценарій NOMAD CHAT без LLM пройдено. Приймання залишається за власником.
Перевірки проведено на ізольованій копії з копією БД і конфігурації.
Мережевий пошук і зовнішні HTTP-запити не виконувалися.

## Результати

| Область | Результат | Доказ |
|---|---|---|
| Start.bat | PASS | Реальний запуск, API /health і /status, WEB, /help, /info, /exit. Код 0, порт звільнено. |
| Start-Dev.bat | PASS | Реальний запуск із локальним .NET SDK, автономне відновлення пакетів, API і CLI доступні, код 0. |
| CLI | PASS | /help, /info, /status, /exit; також привітання й арифметика в початковому прогоні. |
| WEB | PASS | Chrome headless відкрив інтерфейс, кнопка надсилання відобразила арифметичну та невідому відповідь. |
| API | PASS | /api/messages, /api/info, /status, /api/knowledge/search, /api/knowledge/documents. Без токена /api/info повернув 401. |
| Без LLM | PASS | Тимчасовий відсутній runtime дав NOT CONFIGURED. Відповіді mode=base, локальні джерела, невідоме питання без вигаданої відповіді. |
| Відмова через RAM | PASS | NOMAD_RESOURCE_SIM_TOTAL_MB=8192, NOMAD_RESOURCE_SIM_AVAIL_MB=1024. Запит про квантову заплутаність повернув base із причиною відмови в llmNotice; llama-server не запускався. Наступний запит до бази знань успішний. |
| FAQ | PARTIAL | Окремого FAQ-файлу не знайдено. Довідкові матеріали реалізовано як вбудовані документи C# у src/Nomad.Chat/BuiltInKnowledge.cs, які завантажуються в SQLite. |
| WIKI | PARTIAL | Окремого WIKI-файлу не знайдено. У копії БД API повернув 21 SYSTEM-документ, по 7 uk/ru/en. Теми about, commands, knowledge, languages, memory, security, status. |
| Tool Broker | PASS | /api/tools/status, /providers, /capabilities, виконання web.status; цільові тести ToolBrokerTests. |
| Web module | PASS для локального режиму | web.search повернув позначений mock, web.fetch відхилив локальну адресу. Зовнішній пошук і живий HTTP не перевірялися. |

## Перевірка знань

Точний запит «Як відкрити локальний веб-чат?» знайшов builtin:uk:about.
Близький запит «Як запустити веб-чат NOMAD?» знайшов builtin:uk:about.
Запит «Як відкрити веб-чат NOMAD?» спочатку повернув builtin:uk:commands без інструкції запуску.
Після виправлення відповідь містить Start.bat та адресу WEB CHAT.
«Яка погода на Марсі?» повернув повідомлення про відсутність відповіді без джерел.
Російський запит про зберігання даних і англійський про додавання документа повернули відповідні матеріали.

## Виправлення

До вбудованої довідки команд додано інструкцію відкриття веб-чату українською, російською й англійською.
Змінено src/Nomad.Chat/BuiltInKnowledge.cs, додано tests/Nomad.Tests/BuiltInWebChatHelpTests.cs.
Перевірену Nomad.Chat.dll оновлено в app. Оригінали перед виправленням збережено в .tmp-post01g3-independent/pre-fix.
Окремий повторний portable-запуск підтвердив виправлену відповідь.

## Команди та обсяг

Три сценарії охоплювали лаунчери, чат і знання, CLI/WEB/API та можливості.
Фактичні запуски виконано через cmd.exe /d /c call Start.bat і Start-Dev.bat.
Точна команда тестів — dotnet test tests/Nomad.Tests/Nomad.Tests.csproj -c Release --filter "FullyQualifiedName~BuiltInWebChatHelpTests|FullyQualifiedName~HelpTextTests|FullyQualifiedName~ToolBrokerTests|FullyQualifiedName~WebTests|FullyQualifiedName~WebHttpTransportTests|FullyQualifiedName~WebSearchProviderTests" --nologo.
В ізольованій копії використано локальний SDK .tmp-01g2/dotnet/dotnet.exe та NuGet.Config без зовнішніх джерел.
Результат цільових тестів 201/201, 0 пропущено. Повна регресія не запускалася.

Службові перевірки дали 40 результатів у results.json (39 успішних, одна надто вузько очікувала конкретний документ),
18/18 у verify-results.json, 3/3 у fix-verification.json та 5/5 у browser-results.json.
Початкова невдала перевірка браузера була спричинена правилом блокування DNS у тестовому Chrome.
Після дозволу лише 127.0.0.1 повторний браузерний прогін успішний.
Докази й журнали розміщено в .tmp-post01g3-independent.

## Відновлення

Контрольні суми робочих конфігурацій, nomad.db та її наявних WAL/SHM збігаються з початковими.
Тимчасова конфігурація копії відновлена. Реальні моделі не змінювалися.
Після запусків порт 8420 не слухає, процесів NOMAD і llama-server не залишилося.
Візуальний ручний огляд, тривале навантаження та живий зовнішній пошук не перевірялися.
