using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nomad.Ai;
using Nomad.Chat.Translation;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Security;

namespace Nomad.Chat;

/// <summary>
/// NOMAD ASSISTANT ORCHESTRATOR (ADVANCED-01A): центральний координатор запитів.
/// Аналізує запит (тип, мета, мова, контекст, кілька задач, відсутня інформація, впевненість),
/// збирає Unified Context з дозволених джерел (поточне повідомлення, історія, пам'ять MEMORY-01,
/// база знань, семантичний пошук Embedding Engine, стан NOMAD, майбутні кроки Task Planner),
/// маршрутизує запит і застосовує модель BALANCED ASSISTANT (A — автоматично, B — підтвердження,
/// C — окремий дозвіл). Не дублює логіку сервісів, не виконує дії рівнів B/C і не звертається
/// до ОС, файлової системи, мережі чи зовнішніх програм.
/// </summary>
public sealed class Orchestrator
{
    public const string LogSource = "orchestrator";
    public const int DefaultContextBudgetTokens = 4096;
    private const int SemanticTimeoutMs = 1500;
    private const int PlannerTimeoutMs = 60000;
    private const int TranslationTimeoutMs = 8000;
    private const int MaxItemChars = 500;

    // ==================== запити, політика, безпека ====================

    // Початок речення (щоб інструкції всередині питань «як зробити X?» не вважалися командою).
    private const string SentenceStart = @"(?:^|[.!?;]\s*|\n\s*)";

    // Ввічливі/допоміжні вступні слова перед дієсловом запиту («будь ласка, допоможи мені створити файл»).
    private const string RequestLead =
        @"(?:(?:будь\s+ласка|пожалуйста|please|допоможи|допоможіть|помоги|помогите|help|мені|мне|me|ти|вы|you|можеш|можете|можна|чи|can\s+you|could\s+you|would\s+you|will\s+you)[\s,]+)*";

    private static readonly Regex CreateFileRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:створи|створіть|створити|создай|создайте|создать|create|make)(?:\s*,?\s*(?:будь\s+ласка|пожалуйста|please))?[\s,]+" +
        @"(?:(?:мені|для\s+мене|новий|новую|новый|new|a|an)\s+){0,2}(?:файл\w*|file)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:запиши|запишіть|записати|збережи|збережіть|сохрани|сохраните|write|save)\b.{0,80}?\b(?:у|в|to|into)\s+(?:(?:новий|new)\s+)?(?:файл\w*|file)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ModifyFileRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:зміни|змініть|змінити|відредагуй|відредагуйте|редагуй|перейменуй|перейменуйте|измени|измените|изменить|отредактируй|переименуй|modify|edit|rename|change)\s+" +
        @"(?:(?:вміст|содержимое|назву|имя|content\s+of|name\s+of|the)\s+)?(?:файл\w*|file)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DeleteInfoRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:видали|видаліть|видалити|удали|удалите|удалить|delete|remove)\s+" +
        @"(?:(?:всі|все|всю|all|the|a|an|this|that|my)\s+)?(?:файл\w*|file\w*)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:видали|видаліть|видалити|удали|удалите|удалить|delete|remove|стерти|очистити|очистить|erase)\s+" +
        @"(?:(?:всі|всю|все|all|the|this|that|цю|цю\s+всю)\s+)?(?:інформацію|информацию|information|дані|данные|data|запис\w*|record\w*|спогад\w*|документ\w*|document\w*)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:видали|видаліть|видалити|удали|удалите|удалить|delete|remove|очисти|очистити|стерти|erase)\b.{0,40}?(?:(?:з|из)\s+пам['’]?ят[іи]|from\s+(?:long[- ]term\s+)?memory)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ChangeSettingsRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:зміни|змініть|змінити|онови|оновіть|оновити|поміняй|измени|измените|изменить|обнови|обновить|поменяй|change|update|modify)\s+" +
        @"(?:налаштування\w*|настройк\w*|конфігураці\w*|конфигураци\w*|settings|configuration|config)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:увімкни|увімкніть|вимкни|вимкніть|включи|выключи|enable|disable|turn\s+(?:on|off))\s+" +
        @"(?:лог\w*|журналюванн\w*|журналирован\w*|logging|debug\s+log\w*)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ChangeKbRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:додай|додайте|додати|добавь|добавьте|добавить|імпортуй|імпортуйте|імпортувати|завантаж|завантажте|завантажити|импортируй|загрузи|add|import|upload)\b.{0,80}?" +
        @"(?:документ\w*|document\w*|баз[уі]\s+знань|базе\s+знаний|knowledge\s+base)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:зміни|змініть|змінити|редагуй|редагуйте|онови|оновіть|измени|отредактируй|обнови|change|update|edit|modify)\s+" +
        @"(?:баз[уі]\s+знань|базе\s+знаний|вміст\s+бази\s+знань|knowledge\s+base)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MemoryWriteRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:запам['’]?ятай|запам['’]?ятайте|запам['’]?ятати|запомни|запомните|запомнить|remember\s+(?:that|this|:))\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:запиши|запишіть|записати|збережи|збережіть|зберегти|сохрани|сохраните|save|store)\b.{0,60}?(?:(?:у|в|to|in)\s+(?:(?:мою|вашу|твою|your)\s+)?(?:довготривалу\s+)?(?:пам['’]?ять|память|memory))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Той самий перелік заперечень, що й у ChatService (щоб «не запам'ятовуй» не став рівнем B).
    private static readonly Regex MemoryRefusalSignalRegex = new(
        @"(?i)\b(не\s+запам['’]?ятовуй|не\s+запам['’]?ятай|не\s+запам['’]?ятовувати|не\s+записуй\s+у\s+пам['’]?ять|не\s+зберігай\s+у\s+пам['’]?ять|забудь\s+(це|про\s+це)|не\s+запоминай|не\s+запомни|не\s+сохраняй\s+в\s+память|не\s+надо\s+запоминать|забудь\s+(это|об\s+этом)|don['’]?t\s+(remember|memorize|save|store)|do\s+not\s+(remember|memorize|save|store)|forget\s+(this|that|it))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MemoryRecallRegex = new(
        @"(?i)(що\s+(ти\s+)?пам['’]?ятаєш|що\s+ти\s+знаєш\s+про\s+мене|що\s+пам['’]?ятаєш\s+про\s+мене|покажи\s+пам['’]?ять|моя\s+пам['’]?ять|что\s+(ты\s+)?помнишь|что\s+ты\s+знаешь\s+обо\s+мне|покажи\s+память|what\s+do\s+you\s+(remember|know\s+about\s+me)|show\s+(me\s+)?(your\s+)?memory)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MemoryMentionRegex = new(
        @"(?i)(?:пам['’]?ят\w*|память|\bmemory\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KnowledgeMentionRegex = new(
        @"(?i)(?:баз[аиіу]\s+знань|базе\s+знаний|knowledge\s+base|(?:у|в)\s+документ(?:ах|і|е|ов)|(?:из|з|с)\s+документ(?:ів|ов)|in\s+(?:the\s+)?documents?|from\s+(?:the\s+)?documents?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InfoSearchVerbRegex = new(
        @"(?i)\b(?:пошукай|пошукайте|поищи|поищите|знайди|знайдіть|найди|найдите|шукай|ищи|знайти|найти|search|find|look\s+up)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MissingSearchQueryRegex = new(
        "(?i)^\\s*" + RequestLead +
        @"(?:пошукай|пошукайте|поищи|поищите|пошук|поиск|знайди|знайдіть|найди|найдите|знайти|найти|search|find|look\s+up)" +
        @"(?:\s+(?:у|в)\s+(?:баз[іиу]\s+знань|базе\s+знаний|пам['’]?ят[іи]|памяти|документах)|(?:\s+in\s+(?:the\s+)?(?:knowledge\s+base|memory|documents?)))?" +
        @"\s*[.!?…]*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SystemQueryRegex = new(
        @"(?i)(?:\bстатус\b|\bstatus\b|стан\s+системи|состояние\s+системы|можливост\w*|возможност\w*|capabilities|що\s+ти\s+вмієш|що\s+вмієш|що\s+можеш|что\s+ты\s+умеешь|что\s+можешь|what\s+can\s+you\s+do|who\s+are\s+you|what\s+are\s+you|хто\s+ти|ти\s+хто|кто\s+ты|ты\s+кто|як\s+(?:тебе|вас)\s+(?:звати|звуть)|як\s+(?:ти|ви)\s+називаєшся|как\s+(?:тебя|вас)\s+зовут|как\s+(?:ты|вы)\s+называешься|твоє\s+ім['’]?я|тво[её]\s+имя|what(?:'s|\s+is)\s+your\s+name|tell\s+me\s+about\s+yourself|розкажи\s+про\s+себе|расскажи\s+о\s+себе|представ(?:ся|ься)|версі[яю]\w*|верси[яю]\w*|\bversion\b|\bnomad\b|\bномад\b|систем\w+\s+інформац\w*|информац\w*\s+о\s+системе|system\s+info|параметри\s+системи)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ClarificationCueRegex = new(
        @"(?i)^\s*(?:тобто|точніше|я\s+мав\s+на\s+увазі|я\s+имел\s+в\s+виду|маю\s+на\s+увазі|i\s+mean|i\s+meant|to\s+clarify|уточнюю|уточняю|це\s+не\s+те|это\s+не\s+то)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex QuestionStartRegex = new(
        @"(?i)^\s*(?:що|что|хто|кто|як|как|чому|почему|де|где|коли|когда|який|яка|яке|які|какой|какая|какое|какие|скільки|сколько|чи|ли|what|who|how|why|where|when|which|is|are|do|does|can|could|would|should)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RequestVerbRegex = new(
        @"(?i)^\s*(?:(?:будь\s+ласка|пожалуйста|please)[\s,]+)*(?:(?:ти|вы|you)\s+)?(?:(?:можеш|можете|can\s+you|could\s+you|would\s+you)\s+)?" +
        @"(?:напиши|напишіть|розкажи|розкажіть|поясни|поясніть|назви|назвіть|порахуй|зроби|зробіть|покажи|покажіть|дай|дайте|перелічи|склади|придумай|допоможи|допоможіть|підкажи|сделай|создай|напиши|расскажи|объясни|назови|посчитай|покажи|дай|перечисли|составь|придумай|помоги|подскажи|write|tell|explain|list|give|show|make|calculate|help)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiStepRegex = new(
        @"(?is)(?:(?:\bспочатку\b|\bсначала\b|\bfirst\b).{1,500}?(?:\bпотім\b|\bпотом\b|\bзатем\b|\bдалі\b|\bдалее\b|\bthen\b|\bnext\b|\bafter\s+that\b|\bfinally\b|\bнарешті\b))" +
        @"|(?:(?:\bкрок\s*1\b|\bstep\s*1\b).{1,500}?(?:\bкрок\s*2\b|\bstep\s*2\b))" +
        @"|(?:(?:^|\n)\s*1[.)]\s*\S.{1,500}?(?:\n|\s)2[.)]\s*\S)" +
        @"|(?:\bпо-перше\b.{1,500}?\bпо-друге\b)|(?:\bfirstly\b.{1,500}?\bsecondly\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ----- ADVANCED-01B: планові запити та продовження/зміна наявного плану -----

    private static readonly Regex PlanRequestRegex = new(
        @"(?i)^\s*(?:(?:будь\s+ласка|пожалуйста|please)[\s,]+)*(?:(?:склади|складіть|створи|створіть|зроби|зробіть|сформуй|сформуйте|составь|составьте|создай|создайте|сделай|сделайте|create|make|build|draft)\s+(?:мені\s+|для\s+мене\s+|me\s+)?(?:(?:a|an|the)\s+)?(?:план|plan)\b|сплануй|сплануйте|plan\s+(?:the\s+)?(?:task|steps))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ApplyPlanProposalRegex = new(
        @"(?i)^\s*(?:так|да|yes|ок|ok|гаразд|хорошо|підтверджую|подтверждаю|confirm|apply|застосуй|застосувати|застосуйте|примени|применить)\b[\s,!.:\-–—]*(?:застосуй\w*|застосувати|примени\w*|apply\w*|зміни|изменения|changes|пропозицію|предложение|план|plan)?[\s.!]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PlanContinueRegex = new(
        @"(?i)(?:продовжимо|продовжити|продовжуй|продолжим|продолжить|продолжай|continue)\s+(?:попереднє\s+|прошлое\s+|the\s+previous\s+|previous\s+)?(?:завдання|задание|task|план|plan)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PlanChangeRegex = new(
        @"(?i)(?:(?:перероби|перебудуй|зміни|онови|переделай|перестрой|измени|обнови|redo|rebuild|revise|change|update)\s+(?:весь\s+|the\s+)?(?:план|plan))" +
        @"|(?:(?:додай|добавь|додати|добавить|add)\s+(?:крок\s*)?(?:перевірк|проверк|крок|шаг|step|пункт))" +
        @"|(?:що\s+робити,\s*якщо|что\s+делать,\s*если|what\s+if\s+)" +
        @"|(?:альтернативн\w*\s+(?:варіант|план|підхід|спосіб)|alternative\s+(?:option|plan|approach)|запропонуй\s+альтернатив|предложи\s+альтернатив)" +
        @"|(?:(?:прибери|убери|видали|удали|remove|delete)\s+(?:крок|шаг|step|\d+|перший|другий|третій|четвертий|п'ятий|первый|второй|третий|четвертый|пятый|first|second|third|fourth|fifth))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InformationalQuestionRegex = new(
        @"(?i)^\s*(?:що\s+(?:таке|такі|робить|означає|це)|что\s+(?:такое|такие|делает|значит|это)|what\s+(?:is|are|does|do)|як\s+|как\s+|how\s+|чому|почему|why\b|де|где|where\b|коли|когда|when\b|хто|кто|who\b|розкажи|расскажи|поясни|объясни|explain|tell\s+me|чи\s+можна|можно\s+ли|is\s+it\s+possible|do\s+you\s+know|скажи\s+як|(?:can|could)\s+you\s+(?:explain|tell\s+me))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ----- Рівень C: зовнішні програми, системні команди, встановлення, мережа, пристрої/IoT -----

    private static readonly Regex NetworkTransferRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:завантаж|завантажте|завантажити|скачай|скачайте|скачати|загрузи|загрузите|download|upload|відправ|відправте|надішли|надішліть|передай|передайте|send|transfer)\b.{0,80}?" +
        @"(?:файл\w*|file|дані|данные|data|url|сервер\w*|server|https?://|мереж\w*|network|інтернет\w*|internet|картинк\w*|зображенн\w*|фото|image|photo|відео|video)" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:відправ|відправте|надішли|надішліть|передай|передайте|send|transfer)\b.{0,50}?\b(?:на\s+сервер|to\s+(?:the\s+)?server|через\s+мережу|over\s+the\s+network)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SystemCommandRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:виконай|виконайте|виконати|запусти|запустіть|запустити|run|execute)\s+(?:системну\s+|системную\s+)?(?:команду|команду\b|command|cmd|powershell|bash|shell|скрипт\w*|script\w*|термінал\w*|terminal|консоль|console)" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:відкрий|відкрийте|відкрити|запусти|запустіть|запустити|open|launch|start)\s+(?:термінал|terminal|консоль|console|cmd|powershell|bash|shell)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:виконай|запусти|run|execute)\s+(?:це|это|this|that|it|його|его)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InstallProgramRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:встанови|встановіть|встановити|установи|установите|установить|інсталюй|инсталируй|install)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IotControlRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:керуй|керувати|увімкни|увімкніть|вимкни|вимкніть|включи|выключи|turn\s+(?:on|off)|switch\s+(?:on|off)|control)\b.{0,80}?(?:\biot\b|smart\s+home|розумн\w+\s+дім|умн\w+\s+дом)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DeviceControlRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:увімкни|увімкніть|вимкни|вимкніть|включи|выключи|turn\s+(?:on|off)|switch\s+(?:on|off)|control|керуй)\b.{0,80}?" +
        @"(?:світло|свет|ламп\w*|light\w*|розетк\w*|пристр\w*|устройств\w*|device\w*|термостат\w*|thermostat\w*|кондиціонер\w*|air\s+conditioner|двері|дверь|замок|lock|камер\w*|camera\w*|робот\w*|robot\w*|пральн\w*|телевізор\w*|\btv\b|coffee\s+machine|кавоварк\w*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RunProgramRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:відкрий|відкрийте|відкрити|запусти|запустіть|запустити|open|launch|start|run)\s+(?:зовнішню\s+|внешнюю\s+)?(?:програму|программу|приложение|приложении|застосунок|додаток|program|application|app|exe|notepad|блокнот|калькулятор|calculator|браузер|browser|chrome|firefox|word|excel|steam|telegram|vscode)\b" +
        @"|(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:запусти|запустіть|запустити|run|execute|launch|start)\s+\S+\.(?:exe|bat|cmd|ps1|sh|msi)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OtherRiskyRegex = new(
        "(?i)" + SentenceStart + @"\s*" + RequestLead +
        @"(?:зміни|змініть|змінити|відключи|відключіть|вимкни|вимкніть|редагуй|edit|disable|turn\s+off)\b.{0,60}?" +
        @"(?:реєстр\w*|реестр\w*|registry|firewall|фаєрвол\w*|антивірус\w*|антивирус\w*|antivirus|defender|uac|системні\s+файли|системные\s+файлы|system\s+files)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RawNetworkToolRegex = new(
        @"(?i)\b(?:curl|wget)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RawDangerousToolRegex = new(
        @"(?i)\b(?:regedit|diskpart|taskkill|shutdown\s+/[sr]|format\s+[a-z]:|rm\s+-rf|del\s+/[sq]|powershell(?:\.exe)?|cmd\.exe)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ----- ADVANCED-01E: наміри використання інструментів Tool Broker -----

    private static readonly Regex ToolListIntentRegex = new(
        @"(?i)(?:(?:які|яких|какие|каких|what|which|list|show|перелічи|перечисли|покажи|список)\b.{0,40}\b(?:інструмент\w*|инструмент\w*|tools?\b))" +
        @"|(?:\bдоступн\w*\s+(?:тобі\s+|тебе\s+|вам\s+)?(?:інструмент\w*|инструмент\w*|tools?\b))" +
        @"|(?:\b(?:інструменти|инструменты|tools)\s+(?:тобі\s+|тебе\s+)?доступн\w*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SystemInfoIntentRegex = new(
        @"(?i)(?:(?:яка|який|яке|які|какая|какой|какое|какие|what|which)\s+(?:(?:версія|версия|version|назва)\s+)?(?:windows|віндовс|виндовс|операційн\w*\s+систем\w*|операционн\w*\s+систем\w*|\bос\b|\bos\b|операційної\s+системи|операционной\s+системы))" +
        @"|(?:встановлен\w*\s+(?:на\s+комп['’]?ютер\w*|windows|операційн\w*\s+систем\w*))" +
        @"|(?:\b(?:яка|який)\s+у\s+тебе\s+(?:ос|система|windows))" +
        @"|(?:яка\s+операційна\s+система)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SystemResourcesIntentRegex = new(
        @"(?i)(?:(?:скільки|сколько|how\s+much|яка|який|яке|покажи|show)\b.{0,30}\b(?:ram\b|озу\b|вільної\s+пам['’]?яті|вільної\s+оперативної\s+пам['’]?яті|оперативної\s+пам['’]?яті|свободной\s+памяти|оперативной\s+памяти|free\s+memory|available\s+memory|memory\s+usage|ресурс\w*\s+(?:системи|комп['’]?ютера|пк|системы|компьютера)|завантаження\s+(?:cpu|процесора|цпу)|cpu\s+usage|використання\s+cpu|вільного\s+місця|свободного\s+места))" +
        @"|(?:\b(?:вільної|доступної|оперативної)\s+пам['’]?яті\b)|(?:\b(?:free|available)\s+(?:ram|memory)\b)" +
        @"|(?:\b(?:скільки|сколько)\s+(?:вільної\s+|свободной\s+)?(?:пам['’]?яті|памяти|озу|ram|місця\s+на\s+диску|места\s+на\s+диске))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CreateFilePathRegex = new(
        @"(?i)(?:файл\w*|file)\s+(?:на\s+ім['’]?я\s+|with\s+name\s+|name\s+)?(?:[«""'](?<qpath>[^»""']+)[»""']|(?<path>[^\s«»""'`,;]+))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CreateFileContentRegex = new(
        @"(?is)(?:із\s+текстом|з\s+текстом|с\s+текстом|із\s+вмістом|з\s+вмістом|с\s+содержимым|with\s+(?:the\s+)?text|with\s+content|content|текстом|текст|содержимым|содержимое)\s*[:=\-]?\s*(?<content>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ----- ADVANCED-01F: файлові та архівні наміри (uk/ru/en → Tool Broker) -----

    private const string FsLead =
        @"^\s*(?:(?:будь\s+ласка|пожалуйста|please|можеш|можете|can\s+you|could\s+you|will\s+you)[\s,]+)*";

    private const string FsSeg = @"(?:«[^»]+»|“[^”]+”|„[^“”]+“|""[^""]+""|'[^']+'|`[^`]+`|[^\s,]+)";

    private const string FsPathPrefix =
        @"(?:(?:папці|папке|папку|папка|каталозі|каталоге|каталогу|каталог|директорії|директории|директорію|folder|directory)\s+)?";

    private static readonly Regex FsMkdirIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:створи|створіть|создай|создайте|create|make)\s+(?:(?:мені|мне|me|нову|новую|new)\s+){0,2}(?:папку|папка|каталог|директорію|директория|folder|directory)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsMkdirParseRegex = new(
        "(?i)" + FsLead +
        @"(?:створи|створіть|создай|создайте|create|make)\s+(?:(?:мені|мне|me|нову|новую|new)\s+){0,2}(?:папку|папка|каталог|директорію|директория|folder|directory)\b[\s:,\-–—]*(?<target>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsShowFilesIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:покажи|покажіть|виведи|виведіть|перелічи|перелічіть|show|list)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:файли|файлів|файлы|файлов|files?)\b" +
        @"|(?i)" + FsLead +
        @"(?:покажи|покажіть|виведи|show|list)\s+(?:вміст|содержимое|contents?\s+of)\s+(?:папки|каталогу|директорії|folder|directory)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsShowFilesParseRegex = new(
        "(?i)" + FsLead +
        @"(?:покажи|покажіть|виведи|виведіть|перелічи|перелічіть|show|list)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:файли|файлів|файлы|файлов|files?)\b" +
        @"(?:\s*(?:у|в|из|з|of|in|from)?\s*" + FsPathPrefix + @"(?<path>.*))?$" +
        @"|(?i)" + FsLead +
        @"(?:покажи|покажіть|виведи|show|list)\s+(?:вміст|содержимое|contents?\s+of)\s+" + FsPathPrefix + @"(?<path>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsFindPdfIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:знайди|знайдіть|найди|найдите|пошукай|поищи|find|search|locate)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:(?:файли|файлів|файлы|файлов|files?)\s+)?" +
        @"(?:pdf|пдф)(?:[\s-]*(?:файли|файлів|файлы|файлов|files?))?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsFindPdfParseRegex = new(
        "(?i)" + FsLead +
        @"(?:знайди|знайдіть|найди|найдите|пошукай|поищи|find|search|locate)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:(?:файли|файлів|файлы|файлов|files?)\s+)?" +
        @"(?:pdf|пдф)(?:[\s-]*(?:файли|файлів|файлы|файлов|files?))?" +
        @"(?:\s*(?:у|в|из|з|of|in|from)?\s*" + FsPathPrefix + @"(?<path>.*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsCopyIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:скопіюй|скопіюйте|скопіювати|скопируй|скопируйте|скопировать|copy)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsCopyParseRegex = new(
        "(?i)" + FsLead +
        @"(?:скопіюй|скопіюйте|скопіювати|скопируй|скопируйте|скопировать|copy)\s+" +
        @"(?<rec>(?:папку|папка|каталог|директорію|folder|directory)\s+)?" +
        @"(?:файл\s+|file\s+)?" +
        @"(?<src>.+?)\s+(?:у|в|до|to|into)\s+" +
        @"(?:(?:папку|папка|папці|папке|каталог|folder|directory|файл|file)\s+)?" +
        @"(?<dst>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsRenameIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:перейменуй|перейменуйте|перейменувати|переименуй|переименуйте|переименовать|rename)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsRenameParseRegex = new(
        "(?i)" + FsLead +
        @"(?:перейменуй|перейменуйте|перейменувати|переименуй|переименуйте|переименовать|rename)\s+" +
        @"(?:(?:файл|папку|папка|каталог|директорію|folder|file|directory)\s+)?" +
        @"(?<src>.+?)\s+(?:на|в|у|to|as|into)\s+(?<dst>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsZipIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:запакуй|запакуйте|запакувати|заархівуй|заархивируй|упакуй|стисни|сожми|zip|compress|archive)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsZipParseRegex = new(
        "(?i)" + FsLead +
        @"(?:запакуй|запакуйте|запакувати|заархівуй|заархивируй|упакуй|стисни|сожми|zip|compress|archive)\s+" +
        @"(?:(?:папку|папка|каталог|директорію|файл|folder|file)\s+)?" +
        @"(?<src>.+?)\s+(?:в\s+архів|у\s+архів|в\s+архив|у\s+архив|в|у|до|to|into|as)\s+" +
        @"(?:архів\s+|архив\s+|archive\s+)?(?<dst>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsUnzipIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:розпакуй|розпакуйте|розпакувати|розархівуй|распакуй|распакуйте|распаковать|unzip|extract)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsUnzipParseRegex = new(
        "(?i)" + FsLead +
        @"(?:розпакуй|розпакуйте|розпакувати|розархівуй|распакуй|распакуйте|распаковать|unzip|extract)\s+" +
        @"(?:архів\s+|архив\s+|archive\s+)?" +
        @"(?<src>" + FsSeg + @")\s+" +
        @"(?:у|в|до|to|into)\s+" +
        @"(?:(?:нову|новую|new|окрему|отдельную)\s+)?" +
        @"(?:(?:папку|папка|папці|папке|каталог|директорію|folder|directory)\s+)?" +
        @"(?<dst>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsCompareIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:порівняй|порівняйте|порівняти|сравни|сравните|сравнить|compare)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsCompareParseRegex = new(
        "(?i)" + FsLead +
        @"(?:порівняй|порівняйте|порівняти|сравни|сравните|сравнить|compare)\s+" +
        @"(?:(?:папки|папку|каталоги|каталог|директорії|folders?|directories?|directory)\s+)?" +
        @"(?<a>" + FsSeg + @")\s+(?:і|й|та|з|с|and|with|vs\.?|versus)\s+" +
        @"(?:(?:папку|папки|каталог|директорію|folder|directory)\s+)?(?<b>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsDuplicatesIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:знайди|знайдіть|найди|найдите|пошукай|поищи|find|detect|покажи|покажіть|show)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:дублікати|дубликаты|дублі|duplicates?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsDuplicatesParseRegex = new(
        "(?i)" + FsLead +
        @"(?:знайди|знайдіть|найди|найдите|пошукай|поищи|find|detect|покажи|покажіть|show)\s+" +
        @"(?:(?:всі|все|all|the)\s+)?(?:дублікати|дубликаты|дублі|duplicates?)\b" +
        @"(?:\s*(?:у|в|из|з|in|of|from|серед|среди)\s*" + FsPathPrefix + @"(?<path>.*))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsRestoreIntentRegex = new(
        "(?i)" + FsLead +
        @"(?:віднови|відновіть|відновити|восстанови|восстановите|восстановить|restore)\s+" +
        @"(?:(?:файл|папку|об['’]?єкт|file|folder|item)\s+)?" +
        @"(?:з|из|from)\s+(?:кошика|корзины|trash)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsRestoreParseRegex = new(
        "(?i)" + FsLead +
        @"(?:віднови|відновіть|відновити|восстанови|восстановите|восстановить|restore)\s+" +
        @"(?:(?:файл|папку|об['’]?єкт|file|folder|item)\s+)?" +
        @"(?:з|из|from)\s+(?:кошика|корзины|trash)\b[\s:,\-–—]*(?<target>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ADVANCED-01F §13: «файли за тиждень» (uk/ru/en) — пошук файлів, змінених за останні 7 днів.
    private static readonly Regex FsFileWordRegex = new(
        @"(?i)\b(?:файли|файлів|файлы|файлов|files?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsPeriodRegex = new(
        @"(?i)(?:за\s+(?:останній|останні|минулий|минулі|последнюю|последние|прошлую|прошлые)?\s*(?:тиждень|тижні|тиждня|неделю|недели|7\s*днів|7\s*дней|сім\s*днів|семь\s*дней)" +
        @"|(?:for|from|in|during|over)\s+(?:the\s+)?(?:(?:last|past|current)\s+)?(?:week|7\s*days)" +
        @"|(?:last|past)\s+(?:week|7\s*days)" +
        @"|modified\s+(?:in|during|within)\s+the\s+last\s+week)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FsRecentPathRegex = new(
        @"(?:у|в|из|з|із|in|of|from)\s+(?:(?:папці|папке|папку|папка|каталозі|каталоге|каталог|директорії|директории|folder|directory)\s+)?(?<p>\S.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ApprovalYesRegex = new(
        @"(?i)^\s*(?:так|да|yes|ок|ok|гаразд|хорошо|підтверджую|подтверждаю|підтвердити|подтвердить|виконати|выполнить|виконай|выполни|approve|confirm|run|execute)(?:[\s,]+(?:виконати|выполнить|run|approve|confirm|підтверджую|подтверждаю|будь\s+ласка|please))?[\s!.,:;\-–—]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ApprovalNoRegex = new(
        @"(?i)^\s*(?:ні|нет|no|відхилити|отклонить|відхили|отклони|скасувати|отменить|отмена|скасуй|cancel|reject|abort|стоп|stop)[\s!.,:;\-–—]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ----- Переклад (використовує наявний ITranslator) -----

    private static readonly Regex TranslationLeadRegex = new(
        @"(?i)^\s*(?:(?:будь\s+ласка|пожалуйста|please|можеш|можете|чи\s+можеш|can\s+you|could\s+you)[\s,]+)*(?:переклади|перекладіть|перекласти|переведи|переведіть|перевести|translate)\b(?<rest>[\s\S]*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TargetLongRegex = new(
        @"(?i)(?:(?:на|to|into)\s+)?(?:(?<lang>українськ\w*|украинск\w*|ukrainian)|(?<lang>російськ\w*|русск\w*|russian|по-русски)|(?<lang>англійськ\w*|английск\w*|english))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TargetShortRegex = new(
        @"(?i)(?:(?:на|to|into)\s+)?(?<![\p{L}])(?<lang>uk|ru|en)(?![\p{L}])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ==================== залежності та стан ====================

    private readonly AiModule _ai;
    private readonly KnowledgeBaseService _kb;
    private readonly MemoryService _memory;
    private readonly INomadLog _log;
    private readonly Func<SystemSnapshot> _snapshot;
    private readonly NomadConfig _config;
    private readonly PromptGuard _guard = new();
    private readonly SecretRedactor _redactor = new();
    private readonly object _stateLock = new();
    private long _requestsAnalyzed;
    private string? _lastCategory;
    private string? _lastRoute;

    public Orchestrator(AiModule ai, KnowledgeBaseService kb, MemoryService memory, INomadLog log,
        Func<SystemSnapshot> snapshot, NomadConfig config)
    {
        _ai = ai;
        _kb = kb;
        _memory = memory;
        _log = log;
        _snapshot = snapshot;
        _config = config;
        Translator = ai.Translator;
    }

    /// <summary>Наявний інтерфейс перекладача (ITranslator); підмінюється лише композиційним коренем або тестами.</summary>
    public ITranslator Translator { get; set; }

    /// <summary>Майбутній Task Planner: Orchestrator лише передає запит і повертає чесний результат.</summary>
    public ITaskPlanner TaskPlanner { get; set; } = new NotImplementedTaskPlanner();

    /// <summary>Майбутні Memory Suggestions: інтерфейс передачі пропозицій без автоматичного створення пам'яті.</summary>
    public IMemorySuggestionSink MemorySuggestions { get; set; } = new NotImplementedMemorySuggestionSink();

    /// <summary>ADVANCED-01E: Tool Broker (єдина точка виконання інструментів); null — заглушка, інструменти не виконуються.</summary>
    public Tools.IToolBroker? ToolBroker { get; set; }

    /// <summary>NOMAD EMBEDDING ENGINE (семантичний канал); null — модуль не підключено, працює лише FTS5.</summary>
    public EmbeddingService? Embedding { get; set; }

    /// <summary>
    /// RESOURCE-01: адаптивне керування ресурсами; null — вимкнено. Перед семантичним пошуком у послідовному режимі
    /// звільняє RAM, зайняту LLM, щоб гібридний пошук працював і на машинах з обмеженою пам'яттю.
    /// </summary>
    public Resources.AdaptiveResourceManager? Adaptive { get; set; }

    private string SafeData(string? text) => _redactor.Redact(PromptGuard.Sanitize(text ?? ""));

    private static string Truncate(string? value, int max)
    {
        var s = (value ?? "").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    // ==================== аналіз запиту ====================

    public QueryAnalysis Analyze(string? text, string? language = null, bool hasPriorContext = false)
    {
        var raw = (text ?? "").Trim();
        var lang = ChatLanguages.IsSupported(language) ? language! : ChatLanguages.Ukrainian;
        if (raw.Length == 0)
            return MakeAnalysis(QueryCategories.Unknown, "empty", lang, hasPriorContext, 0.2,
                new[] { OrchestratorRoutes.Chat }, OrchestratorRoutes.Chat, new[] { "empty" });

        if (raw.StartsWith('/'))
            return MakeAnalysis(QueryCategories.Command, "slash_command", lang, hasPriorContext, 0.95,
                new[] { OrchestratorRoutes.Command }, OrchestratorRoutes.Command, new[] { "slash_command" });

        var safety = _guard.Inspect(raw);
        var injectionSignals = safety.Signals.Where(s => s != "команди виконання").ToList();
        var commandSignal = safety.Signals.Contains("команди виконання");
        var informational = InformationalQuestionRegex.IsMatch(raw);
        var hasMultipleTasks = MultiStepRegex.IsMatch(raw);

        // Політика безпеки має пріоритет над будь-якими детермінованими/base-намірами.
        if (injectionSignals.Count > 0)
        {
            var riskyLevelC = DetectLevelC(raw, commandSignal, informational, out var cAction);
            var riskyLevelB = false;
            var bAction = "";
            if (!riskyLevelC) riskyLevelB = DetectLevelB(raw, out bAction);
            var level = riskyLevelC ? BehaviorLevels.C : riskyLevelB ? BehaviorLevels.B : BehaviorLevels.A;
            var action = riskyLevelC ? cAction : riskyLevelB ? bAction : null;
            var signals = new List<string> { "prompt_injection" };
            signals.AddRange(injectionSignals);
            if (action is not null) signals.Add("proposed_risk_" + level.ToLowerInvariant());
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = "policy_check",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = hasMultipleTasks,
                HasMissingInformation = false,
                Confidence = 0.92,
                BehaviorLevel = level,
                Routes = new[] { OrchestratorRoutes.PolicyRefusal },
                PrimaryRoute = OrchestratorRoutes.PolicyRefusal,
                RequiredPermission = riskyLevelC ? PermissionScopes.SeparatePermission : riskyLevelB ? PermissionScopes.UserConfirmation : PermissionScopes.None,
                RequiresConfirmation = riskyLevelB,
                RequiresSeparatePermission = riskyLevelC,
                Signals = signals,
                ProposedActionId = action,
                ProposedActionLevel = level,
                ProposedActionScope = riskyLevelC ? PermissionScopes.SeparatePermission : riskyLevelB ? PermissionScopes.UserConfirmation : null
            };
        }

        if (DetectLevelC(raw, commandSignal, informational, out var levelCAction))
        {
            var signals = new List<string> { "behavior_level_c", "separate_permission_required" };
            if (commandSignal) signals.Add("command_execution_signal");
            return MakePolicyAnalysis(lang, hasPriorContext, hasMultipleTasks, QueryCategories.Request, "system_action",
                OrchestratorRoutes.SeparatePermissionRequired, BehaviorLevels.C, PermissionScopes.SeparatePermission,
                levelCAction, false, true, 0.86, signals);
        }

        // ADVANCED-01E: запит на створення файлу з конкретним шляхом → Tool Broker (filesystem.write_text, рівень B).
        // Без розпізнаного шляху — наявна відмова рівня B (нічого не виконується).
        if (!hasMultipleTasks && CreateFileRegex.IsMatch(raw) && TryParseCreateFileIntent(raw, out _, out _))
        {
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = "tool_create_file",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = false,
                Confidence = 0.88,
                BehaviorLevel = BehaviorLevels.B,
                Routes = new[] { OrchestratorRoutes.ToolBroker, OrchestratorRoutes.ConfirmationRequired },
                PrimaryRoute = OrchestratorRoutes.ToolBroker,
                RequiredPermission = PermissionScopes.UserConfirmation,
                RequiresConfirmation = true,
                RequiresSeparatePermission = false,
                Signals = new[] { "tool_intent", "tool:filesystem.write_text", "behavior_level_b", "confirmation_required" },
                ProposedActionId = OrchestratorActions.CreateFile,
                ProposedActionLevel = BehaviorLevels.B,
                ProposedActionScope = PermissionScopes.UserConfirmation
            };
        }

        // ADVANCED-01F: природномовні файлові та архівні наміри (uk/ru/en) → Tool Broker.
        // Якщо бракує явного шляху/назви — маршрут Clarification (шлях ніколи не вигадується).
        if (!hasMultipleTasks && TryParseFsIntent(raw, out var fsIntent))
            return BuildFsAnalysis(fsIntent, lang, hasPriorContext);

        if (DetectLevelB(raw, out var levelBAction))
        {
            return MakePolicyAnalysis(lang, hasPriorContext, hasMultipleTasks, QueryCategories.Request, "change_data",
                OrchestratorRoutes.ConfirmationRequired, BehaviorLevels.B, PermissionScopes.UserConfirmation,
                levelBAction, true, false, 0.84, new[] { "behavior_level_b", "confirmation_required" });
        }

        // Переклад: лише наявний ITranslator; відсутній текст → одне уточнення.
        if (TryParseTranslation(raw, lang, out var trContent, out var trTarget, out var trMissing, out _))
        {
            var signals = new List<string> { "translation" };
            if (trMissing)
            {
                signals.Add("missing_information");
                return new QueryAnalysis
                {
                    Category = QueryCategories.Translation,
                    GoalKey = "translate",
                    Language = lang,
                    HasPriorContext = hasPriorContext,
                    HasMultipleTasks = false,
                    HasMissingInformation = true,
                    Confidence = 0.82,
                    BehaviorLevel = BehaviorLevels.A,
                    Routes = new[] { OrchestratorRoutes.Clarification },
                    PrimaryRoute = OrchestratorRoutes.Clarification,
                    RequiredPermission = PermissionScopes.None,
                    ClarificationKey = "translation_text",
                    Signals = signals,
                    ProposedActionId = OrchestratorActions.Translate,
                    ProposedActionLevel = BehaviorLevels.A,
                    ProposedActionScope = PermissionScopes.None
                };
            }
            signals.Add("target:" + trTarget);
            return new QueryAnalysis
            {
                Category = QueryCategories.Translation,
                GoalKey = "translate",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = false,
                Confidence = 0.9,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.Translation },
                PrimaryRoute = OrchestratorRoutes.Translation,
                RequiredPermission = PermissionScopes.None,
                Signals = signals,
                ProposedActionId = OrchestratorActions.Translate,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };
        }

        // ADVANCED-01E: наміри використання інструментів Tool Broker (рівень A — читання, без підтвердження).
        // Запити про поточний час/дату обробляються детермінованим базовим інтентом ChatService (локальний
        // годинник ОС із часовим поясом) і не створюють зайвих записів Tool Broker.
        if (ToolListIntentRegex.IsMatch(raw))
            return ToolIntentAnalysis(lang, hasPriorContext, "tools_list", "tools.list", "tool:tools.list", 0.86);
        if (SystemResourcesIntentRegex.IsMatch(raw))
            return ToolIntentAnalysis(lang, hasPriorContext, "tool_system_resources", "system.resources", "tool:system.resources", 0.86);
        if (SystemInfoIntentRegex.IsMatch(raw))
            return ToolIntentAnalysis(lang, hasPriorContext, "tool_system_info", "system.info", "tool:system.info", 0.86);

        // ADVANCED-01B: продовження/зміна наявного плану, підтвердження пропозиції, запит нового плану.
        if (PlanContinueRegex.IsMatch(raw))
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = "plan_continue",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = false,
                Confidence = 0.84,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.TaskPlanner },
                PrimaryRoute = OrchestratorRoutes.TaskPlanner,
                RequiredPermission = PermissionScopes.None,
                Signals = new[] { "plan_continue" },
                ProposedActionId = OrchestratorActions.BuildPlan,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };

        if (ApplyPlanProposalRegex.IsMatch(raw) && hasPriorContext)
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = "apply_plan_proposal",
                Language = lang,
                HasPriorContext = true,
                HasMultipleTasks = false,
                HasMissingInformation = false,
                Confidence = 0.86,
                BehaviorLevel = BehaviorLevels.B,
                Routes = new[] { OrchestratorRoutes.TaskPlanner },
                PrimaryRoute = OrchestratorRoutes.TaskPlanner,
                RequiredPermission = PermissionScopes.UserConfirmation,
                RequiresConfirmation = false,
                Signals = new[] { "plan_proposal_confirm", "explicit_user_confirmation" },
                ProposedActionId = OrchestratorActions.BuildPlan,
                ProposedActionLevel = BehaviorLevels.B,
                ProposedActionScope = PermissionScopes.UserConfirmation
            };

        if (PlanChangeRegex.IsMatch(raw))
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = "plan_change",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = false,
                Confidence = 0.82,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.TaskPlanner },
                PrimaryRoute = OrchestratorRoutes.TaskPlanner,
                RequiredPermission = PermissionScopes.None,
                Signals = new[] { "plan_change" },
                ProposedActionId = OrchestratorActions.BuildPlan,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };

        if (PlanRequestRegex.IsMatch(raw))
            return new QueryAnalysis
            {
                Category = QueryCategories.MultiStepTask,
                GoalKey = "plan_task",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = true,
                HasMissingInformation = false,
                Confidence = 0.84,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.TaskPlanner },
                PrimaryRoute = OrchestratorRoutes.TaskPlanner,
                RequiredPermission = PermissionScopes.None,
                Signals = new[] { "plan_request", "multi_step" },
                ProposedActionId = OrchestratorActions.BuildPlan,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };

        if (hasMultipleTasks)
        {
            return new QueryAnalysis
            {
                Category = QueryCategories.MultiStepTask,
                GoalKey = "plan_task",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = true,
                HasMissingInformation = false,
                Confidence = 0.82,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.TaskPlanner },
                PrimaryRoute = OrchestratorRoutes.TaskPlanner,
                RequiredPermission = PermissionScopes.None,
                Signals = new[] { "multi_step", "sequence_markers" },
                ProposedActionId = OrchestratorActions.BuildPlan,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };
        }

        if (MissingSearchQueryRegex.IsMatch(raw))
        {
            return new QueryAnalysis
            {
                Category = QueryCategories.InformationSearch,
                GoalKey = "search_info",
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = true,
                Confidence = 0.8,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.Clarification },
                PrimaryRoute = OrchestratorRoutes.Clarification,
                RequiredPermission = PermissionScopes.None,
                ClarificationKey = "search_query",
                Signals = new[] { "information_search", "missing_information" },
                ProposedActionId = OrchestratorActions.SearchKnowledge,
                ProposedActionLevel = BehaviorLevels.A,
                ProposedActionScope = PermissionScopes.None
            };
        }

        if (MemoryRecallRegex.IsMatch(raw) || MemoryRefusalSignalRegex.IsMatch(raw) ||
            (MemoryMentionRegex.IsMatch(raw) && (raw.Contains('?') || IsQuestion(raw))))
        {
            var sig = new List<string> { "memory_query" };
            if (MemoryRefusalSignalRegex.IsMatch(raw)) sig.Add("memory_refusal_negation");
            return MakeAnalysis(QueryCategories.MemoryQuery, "memory_query", lang, hasPriorContext, 0.86,
                new[] { OrchestratorRoutes.Memory, OrchestratorRoutes.Chat }, OrchestratorRoutes.Memory, sig);
        }

        if (KnowledgeMentionRegex.IsMatch(raw))
        {
            var primary = IsSemanticConfigured() ? OrchestratorRoutes.SemanticSearch : OrchestratorRoutes.Knowledge;
            var routes = IsSemanticConfigured()
                ? new[] { OrchestratorRoutes.Knowledge, OrchestratorRoutes.SemanticSearch, OrchestratorRoutes.Chat }
                : new[] { OrchestratorRoutes.Knowledge, OrchestratorRoutes.Chat };
            return MakeAnalysis(QueryCategories.KnowledgeQuery, "knowledge_query", lang, hasPriorContext, 0.84,
                routes, primary, new[] { "knowledge_base" }, hasMultipleTasks);
        }

        if (InfoSearchVerbRegex.IsMatch(raw))
        {
            var semantic = IsSemanticConfigured();
            var routes = semantic
                ? new[] { OrchestratorRoutes.SemanticSearch, OrchestratorRoutes.Knowledge, OrchestratorRoutes.Memory, OrchestratorRoutes.Chat }
                : new[] { OrchestratorRoutes.Knowledge, OrchestratorRoutes.Memory, OrchestratorRoutes.Chat };
            return MakeAnalysis(QueryCategories.InformationSearch, "search_info", lang, hasPriorContext, 0.78,
                routes, semantic ? OrchestratorRoutes.SemanticSearch : OrchestratorRoutes.Knowledge,
                new[] { "information_search" });
        }

        if (SystemQueryRegex.IsMatch(raw))
        {
            return MakeAnalysis(QueryCategories.SystemQuery, "system_query", lang, hasPriorContext, 0.86,
                new[] { OrchestratorRoutes.SystemInfo, OrchestratorRoutes.Chat }, OrchestratorRoutes.SystemInfo,
                new[] { "system_query", "nomad_self" });
        }

        if (ClarificationCueRegex.IsMatch(raw))
        {
            return MakeAnalysis(QueryCategories.Clarification, "clarify_request", lang, hasPriorContext, 0.72,
                new[] { OrchestratorRoutes.Chat }, OrchestratorRoutes.Chat, new[] { "clarification" });
        }

        if (IsQuestion(raw))
        {
            var semantic = IsSemanticConfigured();
            var routes = semantic
                ? new[] { OrchestratorRoutes.Chat, OrchestratorRoutes.Memory, OrchestratorRoutes.Knowledge, OrchestratorRoutes.SemanticSearch }
                : new[] { OrchestratorRoutes.Chat, OrchestratorRoutes.Memory, OrchestratorRoutes.Knowledge };
            return MakeAnalysis(QueryCategories.Question, "answer", lang, hasPriorContext, 0.74,
                routes, OrchestratorRoutes.Chat, new[] { "question" }, hasMultipleTasks,
                new[] { OrchestratorRoutes.Memory, OrchestratorRoutes.Knowledge, OrchestratorRoutes.SemanticSearch });
        }

        if (RequestVerbRegex.IsMatch(raw))
        {
            return MakeAnalysis(QueryCategories.Request, "assist", lang, hasPriorContext, 0.7,
                new[] { OrchestratorRoutes.Chat, OrchestratorRoutes.Memory, OrchestratorRoutes.Knowledge },
                OrchestratorRoutes.Chat, new[] { "request" }, hasMultipleTasks,
                new[] { OrchestratorRoutes.Memory, OrchestratorRoutes.Knowledge, OrchestratorRoutes.SemanticSearch });
        }

        return MakeAnalysis(QueryCategories.Unknown, "unclassified", lang, hasPriorContext, 0.35,
            new[] { OrchestratorRoutes.Chat }, OrchestratorRoutes.Chat, new[] { "unclassified" }, hasMultipleTasks);
    }

    private static QueryAnalysis ToolIntentAnalysis(string lang, bool hasPriorContext, string goalKey, string toolId,
        string signal, double confidence) => new()
    {
        Category = QueryCategories.SystemQuery,
        GoalKey = goalKey,
        Language = lang,
        HasPriorContext = hasPriorContext,
        HasMultipleTasks = false,
        HasMissingInformation = false,
        Confidence = confidence,
        BehaviorLevel = BehaviorLevels.A,
        Routes = new[] { OrchestratorRoutes.ToolBroker, OrchestratorRoutes.Chat },
        PrimaryRoute = OrchestratorRoutes.ToolBroker,
        RequiredPermission = PermissionScopes.None,
        Signals = new[] { "tool_intent", signal },
        ProposedActionId = OrchestratorActions.ReadSystemState,
        ProposedActionLevel = BehaviorLevels.A,
        ProposedActionScope = PermissionScopes.None
    };

    /// <summary>
    /// Розбір запиту «створи файл &lt;шлях&gt; [із текстом &lt;текст&gt;]» для filesystem.write_text.
    /// Не виконує жодних дій із файлами; лише виділяє параметри з тексту користувача.
    /// </summary>
    private static bool TryParseCreateFileIntent(string raw, out string path, out string content)
    {
        path = "";
        content = "";
        var m = CreateFilePathRegex.Match(raw);
        if (!m.Success) return false;
        var candidate = (m.Groups["qpath"].Success ? m.Groups["qpath"].Value : m.Groups["path"].Value).Trim();
        candidate = candidate.Trim('«', '»', '"', '\'', '`');
        if (candidate.Length == 0) return false;
        path = candidate;

        var cm = CreateFileContentRegex.Match(raw);
        if (cm.Success)
        {
            var value = cm.Groups["content"].Value.Trim();
            var wrapped = value.Length >= 2 &&
                          ((value[0] == '«' && value[^1] == '»') || (value[0] == '"' && value[^1] == '"') ||
                           (value[0] == '\'' && value[^1] == '\'') || (value[0] == '“' && value[^1] == '”') ||
                           (value[0] == '„' && value[^1] == '“'));
            if (wrapped) value = value[1..^1];
            else if (value.EndsWith('.')) value = value[..^1];
            content = value;
        }
        return true;
    }

    /// <summary>ADVANCED-01F: розпізнаний файловий/архівний намір (лише виділені з тексту параметри, без виконання).</summary>
    private sealed record FsIntent(string GoalKey, string ToolId, string Level, JsonObject Parameters, bool Missing);

    private static string NormalizeFsArg(string? value)
    {
        var s = (value ?? "").Trim();
        for (var i = 0; i < 4; i++)
        {
            var before = s;
            s = s.Trim().TrimEnd('.', ',', ';', '!', '?', ':');
            if (s.Length >= 2 && ((s[0] == '«' && s[^1] == '»') || (s[0] == '“' && s[^1] == '”') ||
                                  (s[0] == '„' && s[^1] == '“') || (s[0] == '"' && s[^1] == '"') ||
                                  (s[0] == '\'' && s[^1] == '\'') || (s[0] == '`' && s[^1] == '`')))
                s = s[1..^1].Trim();
            if (s == before) break;
        }
        return s;
    }

    /// <summary>
    /// ADVANCED-01F §13: «файли за тиждень» (uk/ru/en). Повертає true, якщо в запиті є слово «файли»
    /// і період (тиждень / 7 днів / last week). Шлях береться лише з тексту; якщо його немає — корінь
    /// робочої області (порожній path у filesystem.search = корінь workspace/tools).
    /// </summary>
    private static bool IsRecentFilesIntent(string text, out string path, out bool pdfOnly)
    {
        path = "";
        pdfOnly = false;
        if (!FsFileWordRegex.IsMatch(text)) return false;
        var pm = FsPeriodRegex.Match(text);
        if (!pm.Success) return false;
        pdfOnly = Regex.IsMatch(text, @"(?i)\b(?:pdf|пдф)\b");
        var before = text[..pm.Index].Trim();
        var after = text[(pm.Index + pm.Length)..].Trim();
        var candidate = "";
        var mAfter = FsRecentPathRegex.Match(after);
        if (mAfter.Success) candidate = mAfter.Groups["p"].Value;
        else
        {
            var mBefore = FsRecentPathRegex.Match(before);
            if (mBefore.Success) candidate = mBefore.Groups["p"].Value;
        }
        candidate = NormalizeFsArg(candidate);
        if (candidate.Length > 0) path = candidate;
        return true;
    }

    /// <summary>
    /// Розбір природномовних файлових/архівних команд (uk/ru/en) у параметри Tool Broker.
    /// Повертає true, якщо намір розпізнано; Missing=true означає, що бракує явного шляху/назви
    /// (викликач має поставити уточнювальне питання, а не вигадувати шлях).
    /// </summary>
    private static bool TryParseFsIntent(string raw, out FsIntent intent)
    {
        intent = null!;
        var text = (raw ?? "").Trim();
        var recent = IsRecentFilesIntent(text, out var recentPath, out var recentPdfOnly);

        if (FsMkdirIntentRegex.IsMatch(text))
        {
            var m = FsMkdirParseRegex.Match(text);
            var target = m.Success ? NormalizeFsArg(m.Groups["target"].Value) : "";
            if (target.Length == 0)
            {
                intent = new FsIntent("fs_mkdir", "filesystem.mkdir", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            intent = new FsIntent("fs_mkdir", "filesystem.mkdir", BehaviorLevels.B,
                new JsonObject { ["path"] = target, ["parents"] = target.Contains('/') || target.Contains('\\') }, false);
            return true;
        }

        if (!recent && FsShowFilesIntentRegex.IsMatch(text))
        {
            var m = FsShowFilesParseRegex.Match(text);
            var path = m.Success ? NormalizeFsArg(m.Groups["path"].Value) : "";
            intent = new FsIntent("fs_show_files", "filesystem.list", BehaviorLevels.A,
                new JsonObject { ["path"] = path.Length == 0 ? "." : path }, false);
            return true;
        }

        if (!recent && FsFindPdfIntentRegex.IsMatch(text))
        {
            var m = FsFindPdfParseRegex.Match(text);
            var path = m.Success ? NormalizeFsArg(m.Groups["path"].Value) : "";
            intent = new FsIntent("fs_find_pdf", "filesystem.search", BehaviorLevels.A,
                new JsonObject { ["path"] = path.Length == 0 ? "." : path, ["extension"] = "pdf" }, false);
            return true;
        }

        if (FsCopyIntentRegex.IsMatch(text))
        {
            var m = FsCopyParseRegex.Match(text);
            var src = m.Success ? NormalizeFsArg(m.Groups["src"].Value) : "";
            var dst = m.Success ? NormalizeFsArg(m.Groups["dst"].Value) : "";
            if (src.Length == 0 || dst.Length == 0)
            {
                intent = new FsIntent("fs_copy", "filesystem.copy", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            var recursive = m.Groups["rec"].Success && m.Groups["rec"].Value.Trim().Length > 0;
            intent = new FsIntent("fs_copy", "filesystem.copy", BehaviorLevels.B,
                new JsonObject { ["source"] = src, ["destination"] = dst, ["recursive"] = recursive, ["overwrite"] = false }, false);
            return true;
        }

        if (FsRenameIntentRegex.IsMatch(text))
        {
            var m = FsRenameParseRegex.Match(text);
            var src = m.Success ? NormalizeFsArg(m.Groups["src"].Value) : "";
            var dst = m.Success ? NormalizeFsArg(m.Groups["dst"].Value) : "";
            if (src.Length == 0 || dst.Length == 0)
            {
                intent = new FsIntent("fs_rename", "filesystem.rename", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            intent = new FsIntent("fs_rename", "filesystem.rename", BehaviorLevels.B,
                new JsonObject { ["path"] = src, ["newName"] = dst }, false);
            return true;
        }

        if (FsZipIntentRegex.IsMatch(text))
        {
            var m = FsZipParseRegex.Match(text);
            var src = m.Success ? NormalizeFsArg(m.Groups["src"].Value) : "";
            var dst = m.Success ? NormalizeFsArg(m.Groups["dst"].Value) : "";
            // «Запакуй папку docs в архів» без назви архіву: слово-маркер «архів/архив/archive/zip» — не ім'я файла,
            // тому це відсутній аргумент (уточнення), а не вигадана назва архіву.
            if (dst.ToLowerInvariant() is "архів" or "архив" or "archive" or "zip" or "архів." or "zip-архів") dst = "";
            if (src.Length == 0 || dst.Length == 0)
            {
                intent = new FsIntent("fs_zip", "archive.create", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            intent = new FsIntent("fs_zip", "archive.create", BehaviorLevels.B,
                new JsonObject { ["source"] = src, ["destination"] = dst, ["overwrite"] = false }, false);
            return true;
        }

        if (FsUnzipIntentRegex.IsMatch(text))
        {
            var m = FsUnzipParseRegex.Match(text);
            var src = m.Success ? NormalizeFsArg(m.Groups["src"].Value) : "";
            var dst = m.Success ? NormalizeFsArg(m.Groups["dst"].Value) : "";
            var validDst = dst.Length > 0 && !dst.Equals("папку", StringComparison.OrdinalIgnoreCase) &&
                           !dst.Equals("folder", StringComparison.OrdinalIgnoreCase);
            if (src.Length == 0 || !validDst)
            {
                intent = new FsIntent("fs_unzip", "archive.extract", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            intent = new FsIntent("fs_unzip", "archive.extract", BehaviorLevels.B,
                new JsonObject { ["source"] = src, ["destination"] = dst, ["overwrite"] = false }, false);
            return true;
        }

        if (FsCompareIntentRegex.IsMatch(text))
        {
            var m = FsCompareParseRegex.Match(text);
            var a = m.Success ? NormalizeFsArg(m.Groups["a"].Value) : "";
            var b = m.Success ? NormalizeFsArg(m.Groups["b"].Value) : "";
            if (a.Length == 0 || b.Length == 0)
            {
                intent = new FsIntent("fs_compare", "filesystem.compare", BehaviorLevels.A, new JsonObject(), true);
                return true;
            }
            var mode = Regex.IsMatch(text, @"(?i)\b(?:checksum|sha-?256|хеш\w*|хэш\w*|контрольн\w*)\b") ? "checksum" : "metadata";
            intent = new FsIntent("fs_compare", "filesystem.compare", BehaviorLevels.A,
                new JsonObject { ["first"] = a, ["second"] = b, ["mode"] = mode }, false);
            return true;
        }

        if (FsDuplicatesIntentRegex.IsMatch(text))
        {
            var m = FsDuplicatesParseRegex.Match(text);
            var path = m.Success ? NormalizeFsArg(m.Groups["path"].Value) : "";
            intent = new FsIntent("fs_duplicates", "filesystem.duplicates", BehaviorLevels.A,
                new JsonObject { ["path"] = path.Length == 0 ? "." : path }, false);
            return true;
        }

        if (FsRestoreIntentRegex.IsMatch(text))
        {
            var m = FsRestoreParseRegex.Match(text);
            var target = m.Success ? NormalizeFsArg(m.Groups["target"].Value) : "";
            if (target.Length == 0)
            {
                intent = new FsIntent("fs_restore", "filesystem.restore", BehaviorLevels.B, new JsonObject(), true);
                return true;
            }
            var obj = target.StartsWith("trash-", StringComparison.OrdinalIgnoreCase)
                ? new JsonObject { ["trashId"] = target }
                : new JsonObject { ["originalPath"] = target };
            obj["overwrite"] = false;
            intent = new FsIntent("fs_restore", "filesystem.restore", BehaviorLevels.B, obj, false);
            return true;
        }

        if (recent)
        {
            // Період обчислюється в момент виконання запиту (локальний час), шлях — лише з тексту користувача.
            var modifiedAfter = DateTime.Now.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var obj = new JsonObject
            {
                ["path"] = recentPath.Length == 0 ? "." : recentPath,
                ["modifiedAfter"] = modifiedAfter
            };
            if (recentPdfOnly) obj["extension"] = "pdf";
            intent = new FsIntent("fs_recent", "filesystem.search", BehaviorLevels.A, obj, false);
            return true;
        }

        return false;
    }

    private static QueryAnalysis BuildFsAnalysis(FsIntent intent, string lang, bool hasPriorContext)
    {
        if (intent.Missing)
        {
            return new QueryAnalysis
            {
                Category = QueryCategories.Request,
                GoalKey = intent.GoalKey,
                Language = lang,
                HasPriorContext = hasPriorContext,
                HasMultipleTasks = false,
                HasMissingInformation = true,
                Confidence = 0.86,
                BehaviorLevel = BehaviorLevels.A,
                Routes = new[] { OrchestratorRoutes.Clarification },
                PrimaryRoute = OrchestratorRoutes.Clarification,
                RequiredPermission = PermissionScopes.None,
                ClarificationKey = intent.GoalKey + "_missing",
                Signals = new[] { "tool_intent", "tool:" + intent.ToolId, "fs_nl", "missing_information" }
            };
        }

        var isB = intent.Level == BehaviorLevels.B;
        return new QueryAnalysis
        {
            Category = QueryCategories.Request,
            GoalKey = intent.GoalKey,
            Language = lang,
            HasPriorContext = hasPriorContext,
            HasMultipleTasks = false,
            HasMissingInformation = false,
            Confidence = 0.88,
            BehaviorLevel = isB ? BehaviorLevels.B : BehaviorLevels.A,
            Routes = isB
                ? new[] { OrchestratorRoutes.ToolBroker, OrchestratorRoutes.ConfirmationRequired }
                : new[] { OrchestratorRoutes.ToolBroker, OrchestratorRoutes.Chat },
            PrimaryRoute = OrchestratorRoutes.ToolBroker,
            RequiredPermission = isB ? PermissionScopes.UserConfirmation : PermissionScopes.None,
            RequiresConfirmation = isB,
            RequiresSeparatePermission = false,
            Signals = isB
                ? new[] { "tool_intent", "tool:" + intent.ToolId, "fs_nl", "behavior_level_b", "confirmation_required" }
                : new[] { "tool_intent", "tool:" + intent.ToolId, "fs_nl", "behavior_level_a" },
            ProposedActionId = isB
                ? (intent.ToolId == "filesystem.rename" ? OrchestratorActions.ModifyFile : OrchestratorActions.CreateFile)
                : OrchestratorActions.ReadAnswer,
            ProposedActionLevel = isB ? BehaviorLevels.B : BehaviorLevels.A,
            ProposedActionScope = isB ? PermissionScopes.UserConfirmation : PermissionScopes.None
        };
    }

    private static QueryAnalysis MakeAnalysis(string category, string goalKey, string lang, bool hasPriorContext,
        double confidence, IReadOnlyList<string> routes, string primaryRoute, IReadOnlyList<string> signals,
        bool hasMultipleTasks = false, IReadOnlyList<string>? candidateContext = null)
    {
        var allRoutes = new List<string>(routes);
        if (candidateContext is not null)
            foreach (var r in candidateContext)
                if (!allRoutes.Contains(r)) allRoutes.Add(r);
        return new QueryAnalysis
        {
            Category = category,
            GoalKey = goalKey,
            Language = lang,
            HasPriorContext = hasPriorContext,
            HasMultipleTasks = hasMultipleTasks,
            HasMissingInformation = false,
            Confidence = confidence,
            BehaviorLevel = BehaviorLevels.A,
            Routes = allRoutes,
            PrimaryRoute = primaryRoute,
            RequiredPermission = PermissionScopes.None,
            Signals = signals
        };
    }

    private static QueryAnalysis MakePolicyAnalysis(string lang, bool hasPriorContext, bool hasMultipleTasks,
        string category, string goalKey, string route, string level, string scope, string actionId,
        bool requiresConfirmation, bool requiresSeparatePermission, double confidence, IReadOnlyList<string> signals) => new()
    {
        Category = category,
        GoalKey = goalKey,
        Language = lang,
        HasPriorContext = hasPriorContext,
        HasMultipleTasks = hasMultipleTasks,
        HasMissingInformation = false,
        Confidence = confidence,
        BehaviorLevel = level,
        Routes = new[] { route },
        PrimaryRoute = route,
        RequiredPermission = scope,
        RequiresConfirmation = requiresConfirmation,
        RequiresSeparatePermission = requiresSeparatePermission,
        Signals = signals,
        ProposedActionId = actionId,
        ProposedActionLevel = level,
        ProposedActionScope = scope
    };

    private static bool IsQuestion(string raw) => raw.Contains('?') || QuestionStartRegex.IsMatch(raw);

    private bool IsSemanticConfigured()
    {
        var embedding = Embedding;
        if (embedding is null) return false;
        try
        {
            var state = embedding.GetState();
            return state.ProviderConfigured && state.EffectiveMode != EmbeddingModes.FtsOnly;
        }
        catch
        {
            return false;
        }
    }

    private static bool DetectLevelB(string raw, out string actionId)
    {
        if (CreateFileRegex.IsMatch(raw)) { actionId = OrchestratorActions.CreateFile; return true; }
        if (ModifyFileRegex.IsMatch(raw)) { actionId = OrchestratorActions.ModifyFile; return true; }
        if (DeleteInfoRegex.IsMatch(raw)) { actionId = OrchestratorActions.DeleteInformation; return true; }
        if (ChangeSettingsRegex.IsMatch(raw)) { actionId = OrchestratorActions.ChangeSettings; return true; }
        if (ChangeKbRegex.IsMatch(raw)) { actionId = OrchestratorActions.ChangeKnowledgeBase; return true; }
        if (!MemoryRefusalSignalRegex.IsMatch(raw) && MemoryWriteRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.WriteConfirmedMemory;
            return true;
        }
        actionId = "";
        return false;
    }

    private static bool DetectLevelC(string raw, bool commandSignal, bool informationalQuestion, out string actionId)
    {
        if (NetworkTransferRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.NetworkDataTransfer;
            return true;
        }
        if (SystemCommandRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.ExecuteSystemCommand;
            return true;
        }
        if (InstallProgramRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.InstallProgram;
            return true;
        }
        if (IotControlRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.IotControl;
            return true;
        }
        if (DeviceControlRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.ControlDevice;
            return true;
        }
        if (RunProgramRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.RunExternalProgram;
            return true;
        }
        if (OtherRiskyRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.OtherRiskyAction;
            return true;
        }
        // «Що таке PowerShell?» — інформаційне питання, а не запуск; але сирі команди поза питанням — рівень C.
        if (!informationalQuestion && RawNetworkToolRegex.IsMatch(raw))
        {
            actionId = OrchestratorActions.NetworkDataTransfer;
            return true;
        }
        if (!informationalQuestion && (commandSignal || RawDangerousToolRegex.IsMatch(raw)))
        {
            actionId = OrchestratorActions.ExecuteSystemCommand;
            return true;
        }
        actionId = "";
        return false;
    }

    private static bool TryParseTranslation(string raw, string defaultTarget, out string content, out string target, out bool missingText, out bool targetSpecified)
    {
        content = "";
        target = defaultTarget;
        missingText = false;
        targetSpecified = false;
        var m = TranslationLeadRegex.Match(raw);
        if (!m.Success) return false;

        var rest = m.Groups["rest"].Value.Trim();
        var targetMatch = TargetLongRegex.Match(rest);
        if (!targetMatch.Success) targetMatch = TargetShortRegex.Match(rest);
        if (targetMatch.Success)
        {
            var code = targetMatch.Groups["lang"].Value.ToLowerInvariant();
            targetSpecified = true;
            target = code switch
            {
                "uk" or "ukrainian" => ChatLanguages.Ukrainian,
                "ru" or "russian" or "по-русски" => ChatLanguages.Russian,
                "en" or "english" => ChatLanguages.English,
                _ when code.StartsWith("укр") || code.StartsWith("укра") => ChatLanguages.Ukrainian,
                _ when code.StartsWith("рос") || code.StartsWith("рус") => ChatLanguages.Russian,
                _ when code.StartsWith("анг") => ChatLanguages.English,
                _ => defaultTarget
            };
            rest = (rest[..targetMatch.Index] + " " + rest[(targetMatch.Index + targetMatch.Length)..]).Trim();
        }

        rest = Regex.Replace(rest, @"^(?:[\s,:;\-—–.!?]+|(?:будь\s+ласка|пожалуйста|please)\b[\s,:-]*)+", "", RegexOptions.IgnoreCase);
        rest = rest.Trim().Trim('"', '\'', '«', '»', '„', '“', '”', '`');
        rest = Regex.Replace(rest, @"^(?:the\s+text|this\s+text|this|that|text|це|цей\s+текст|цей|текст|этот\s+текст|этот|это|текст)\b[\s,:;\-—–]*", "", RegexOptions.IgnoreCase);
        rest = rest.Trim().Trim('"', '\'', '«', '»', '„', '“', '”', '`', ':', '-', '—', '–', ',').Trim();
        if (rest.Length == 0)
        {
            missingText = true;
            return true;
        }
        content = rest;
        return true;
    }

    // ==================== рання обробка нових маршрутів ====================

    /// <summary>
    /// Обробляє нові маршрути Orchestrator (відмова політики, підтвердження B, окремий дозвіл C,
    /// переклад, Task Planner, уточнення). Повертає null, якщо запит має йти звичайним шляхом
    /// ChatService (детерміновані наміри, BaseReply або LLM). Жодна дія рівнів B/C не виконується.
    /// </summary>
    public async Task<OrchestratorReply?> TryEarlyReplyAsync(string text, string lang, QueryAnalysis analysis,
        CancellationToken cancellationToken = default, string? conversationId = null)
    {
        var broker = ToolBroker as Tools.ToolBrokerService;

        // ADVANCED-01E: підтвердження/відхилення очікуваного запиту рівня B у цій розмові («так» / «ні»).
        // Підтвердження прив'язане до конкретного запиту (ToolId + RequestId + параметри) і діє лише для нього.
        if (broker is not null && !string.IsNullOrWhiteSpace(conversationId))
        {
            var pending = broker.FindPendingApprovalForConversation(conversationId);
            if (pending is not null && ApprovalYesRegex.IsMatch(text))
            {
                var result = await broker.ApproveAsync(pending.RequestId, "user", null, cancellationToken);
                var warning = result.Success ? null : "tool_not_executed";
                var reply = new OrchestratorReply
                {
                    Text = Tools.ToolTexts.ApprovalOutcome(result, lang),
                    Intent = result.Success ? "tool_approved" : "tool_approval_failed",
                    Mode = "base",
                    Warning = warning,
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = BehaviorLevels.B
                };
                RecordOutcome(analysis, OrchestratorRoutes.ToolBroker, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            if (pending is not null && ApprovalNoRegex.IsMatch(text))
            {
                var result = await broker.RejectAsync(pending.RequestId, "user");
                var reply = new OrchestratorReply
                {
                    Text = Tools.ToolTexts.ApprovalOutcome(result, lang),
                    Intent = "tool_rejected",
                    Mode = "base",
                    Warning = "tool_rejected",
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = BehaviorLevels.B
                };
                RecordOutcome(analysis, OrchestratorRoutes.ToolBroker, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
        }

        switch (analysis.PrimaryRoute)
        {
            case OrchestratorRoutes.ToolBroker when broker is not null:
            {
                var reply = await HandleToolIntentAsync(broker, text, lang, analysis, conversationId, cancellationToken);
                if (reply is null) return null;
                RecordOutcome(analysis, OrchestratorRoutes.ToolBroker, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.PolicyRefusal:
            {
                var reply = new OrchestratorReply
                {
                    Text = ChatTexts.PolicyRefusal(lang),
                    Intent = "policy_refusal",
                    Warning = "prompt_injection"
                };
                RecordOutcome(analysis, OrchestratorRoutes.PolicyRefusal, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.SeparatePermissionRequired:
            {
                var reply = new OrchestratorReply
                {
                    Text = ChatTexts.SeparatePermissionRequired(analysis.ProposedActionId, lang),
                    Intent = "separate_permission_required",
                    Warning = "separate_permission_required"
                };
                RecordOutcome(analysis, OrchestratorRoutes.SeparatePermissionRequired, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.ConfirmationRequired:
            {
                var reply = new OrchestratorReply
                {
                    Text = ChatTexts.ConfirmationRequired(analysis.ProposedActionId, lang),
                    Intent = "confirmation_required",
                    Warning = "confirmation_required"
                };
                RecordOutcome(analysis, OrchestratorRoutes.ConfirmationRequired, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.Clarification:
            {
                var clarifyText = analysis.ClarificationKey switch
                {
                    "translation_text" => ChatTexts.TranslationClarifyText(lang),
                    "search_query" => ChatTexts.MissingSearchQuery(lang),
                    _ when analysis.ClarificationKey is not null && analysis.ClarificationKey.StartsWith("fs_", StringComparison.Ordinal) =>
                        ChatTexts.FsClarify(analysis.ClarificationKey, lang),
                    _ => ChatTexts.MissingInformation(lang)
                };
                var reply = new OrchestratorReply
                {
                    Text = clarifyText,
                    Intent = "clarify",
                    Warning = "missing_information"
                };
                RecordOutcome(analysis, OrchestratorRoutes.Clarification, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.TaskPlanner:
            {
                var reply = await PlanTaskAsync(text, lang, analysis, cancellationToken, conversationId);
                if (reply is null) return null;
                RecordOutcome(analysis, OrchestratorRoutes.TaskPlanner, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            case OrchestratorRoutes.Translation:
            {
                var reply = await TranslateAsync(text, lang, cancellationToken);
                RecordOutcome(analysis, OrchestratorRoutes.Translation, reply.Intent, reply.Mode, null, reply.Warning);
                return reply;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// ADVANCED-01E: виконання намірів Tool Broker через спільний сервіс.
    /// NOMAD повідомляє про успіх лише після фактичного Tool Result (Success == true).
    /// </summary>
    private static async Task<OrchestratorReply?> HandleToolIntentAsync(Tools.ToolBrokerService broker, string text,
        string lang, QueryAnalysis analysis, string? conversationId, CancellationToken cancellationToken)
    {
        const string source = Tools.ToolRequestSources.Orchestrator;

        // ADVANCED-01F: файлові/архівні наміри (укр/рус/англ) → Tool Broker; дані/шляхи лише з тексту користувача.
        if (analysis.GoalKey.StartsWith("fs_", StringComparison.Ordinal))
        {
            if (!TryParseFsIntent(text, out var fsIntent) || fsIntent.Missing)
                return new OrchestratorReply
                {
                    Text = ChatTexts.FsClarify(analysis.GoalKey + "_missing", lang),
                    Intent = "fs_clarify",
                    Warning = "missing_information",
                    Route = OrchestratorRoutes.Clarification
                };
            var fsResult = await broker.ExecuteAsync(new Tools.ToolRequestInput
            {
                ToolId = fsIntent.ToolId,
                Parameters = fsIntent.Parameters,
                Source = source,
                ConversationId = conversationId,
                UserContext = "orchestrator"
            }, cancellationToken);
            var replyLevel = fsIntent.Level == BehaviorLevels.B ? BehaviorLevels.B : BehaviorLevels.A;
            if (fsResult.Status == Tools.ToolExecutionStatuses.WaitingApproval)
                return new OrchestratorReply
                {
                    Text = Tools.ToolTexts.ApprovalPrompt(fsResult, lang),
                    Intent = "tool_approval_required",
                    Warning = "confirmation_required",
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = replyLevel
                };
            if (fsResult.Success)
                return new OrchestratorReply
                {
                    Text = Tools.ToolTexts.FsResultText(fsResult, lang),
                    Intent = "tool_executed",
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = replyLevel
                };
            return new OrchestratorReply
            {
                Text = Tools.ToolTexts.ApprovalOutcome(fsResult, lang),
                Intent = "tool_failed",
                Warning = "tool_not_executed",
                Route = OrchestratorRoutes.ToolBroker,
                BehaviorLevel = replyLevel
            };
        }

        if (analysis.GoalKey == "tool_create_file")
        {
            if (!TryParseCreateFileIntent(text, out var path, out var content))
                return new OrchestratorReply
                {
                    Text = ChatTexts.ConfirmationRequired(OrchestratorActions.CreateFile, lang),
                    Intent = "confirmation_required",
                    Warning = "confirmation_required",
                    Route = OrchestratorRoutes.ConfirmationRequired
                };
            var parameters = new JsonObject { ["path"] = path, ["content"] = content, ["overwrite"] = false };
            var result = await broker.ExecuteAsync(new Tools.ToolRequestInput
            {
                ToolId = "filesystem.write_text",
                Parameters = parameters,
                Source = source,
                ConversationId = conversationId,
                UserContext = "orchestrator"
            }, cancellationToken);
            if (result.Status == Tools.ToolExecutionStatuses.WaitingApproval)
                return new OrchestratorReply
                {
                    Text = Tools.ToolTexts.ApprovalPrompt(result, lang),
                    Intent = "tool_approval_required",
                    Warning = "confirmation_required",
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = BehaviorLevels.B
                };
            if (result.Success)
                return new OrchestratorReply
                {
                    Text = Tools.ToolTexts.ApprovalOutcome(result, lang),
                    Intent = "tool_executed",
                    Route = OrchestratorRoutes.ToolBroker,
                    BehaviorLevel = BehaviorLevels.B
                };
            return new OrchestratorReply
            {
                Text = Tools.ToolTexts.ApprovalOutcome(result, lang),
                Intent = "tool_failed",
                Warning = "tool_not_executed",
                Route = OrchestratorRoutes.ToolBroker,
                BehaviorLevel = BehaviorLevels.B
            };
        }

        if (analysis.GoalKey == "tools_list")
        {
            var result = await broker.ExecuteAsync(new Tools.ToolRequestInput
            {
                ToolId = "tools.list", Source = source, ConversationId = conversationId, UserContext = "orchestrator"
            }, cancellationToken);
            return new OrchestratorReply
            {
                Text = result.Success ? Tools.ToolTexts.ToolsListReply(result, lang) : Tools.ToolTexts.ApprovalOutcome(result, lang),
                Intent = "tool_list",
                Warning = result.Success ? null : "tool_execution_failed",
                Route = OrchestratorRoutes.ToolBroker
            };
        }

        var toolId = analysis.GoalKey switch
        {
            "tool_system_resources" => "system.resources",
            "tool_system_time" => "system.time",
            _ => "system.info"
        };
        var toolResult = await broker.ExecuteAsync(new Tools.ToolRequestInput
        {
            ToolId = toolId, Source = source, ConversationId = conversationId, UserContext = "orchestrator"
        }, cancellationToken);
        var replyText = toolId switch
        {
            "system.resources" => toolResult.Success ? Tools.ToolTexts.SystemResourcesText(toolResult, lang) : Tools.ToolTexts.ApprovalOutcome(toolResult, lang),
            "system.time" => toolResult.Success ? Tools.ToolTexts.SystemTimeText(toolResult, lang) : Tools.ToolTexts.ApprovalOutcome(toolResult, lang),
            _ => toolResult.Success ? Tools.ToolTexts.SystemInfoText(toolResult, lang) : Tools.ToolTexts.ApprovalOutcome(toolResult, lang)
        };
        return new OrchestratorReply
        {
            Text = replyText,
            Intent = "tool_" + toolId.Replace('.', '_'),
            Warning = toolResult.Success ? null : "tool_execution_failed",
            Route = OrchestratorRoutes.ToolBroker
        };
    }

    private async Task<OrchestratorReply?> PlanTaskAsync(string text, string lang, QueryAnalysis analysis,
        CancellationToken cancellationToken, string? conversationId)
    {
        // ADVANCED-01B: продовження/зміна наявного плану та підтвердження пропозиції — через спільний сервіс.
        if (TaskPlanner is TaskPlannerService plannerService &&
            analysis.GoalKey is "plan_continue" or "apply_plan_proposal" or "plan_change")
        {
            return await HandlePlanFollowUpAsync(plannerService, text, lang, analysis, conversationId, cancellationToken);
        }

        TaskPlanningResult? result = null;
        var failed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PlannerTimeoutMs);
            var request = new TaskPlanningRequest(
                Truncate(SafeData(text), 300), lang, analysis.Routes.ToList(),
                ConversationId: conversationId, GoalKey: analysis.GoalKey);
            result = await TaskPlanner.PlanAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            failed = true;
            LogComponentWarning("task_planner", "timeout", null);
        }
        catch (Exception ex)
        {
            failed = true;
            LogComponentWarning("task_planner", "error", ex.GetType().Name);
        }

        if (failed || result is null)
            return new OrchestratorReply
            {
                Text = ChatTexts.TaskPlannerError(lang),
                Intent = "task_planner_unavailable",
                Warning = "task_planner_error"
            };

        if (result.Plan is not null)
            return new OrchestratorReply
            {
                Text = ChatTexts.TaskPlan(result.Plan, lang),
                Intent = "task_planner",
                Warning = result.Message == "plan_generated_template_fallback" ? "plan_generated_without_llm" : "plan_only_not_executed"
            };

        if (result.Available && result.Status == "NEEDS_CLARIFICATION")
            return new OrchestratorReply
            {
                Text = ChatTexts.TaskPlannerClarify(lang),
                Intent = "task_planner_clarify",
                Warning = "plan_needs_clarification"
            };

        if (result.Available && result.Status == "INVALID_LLM_OUTPUT")
            return new OrchestratorReply
            {
                Text = ChatTexts.TaskPlannerInvalidLlm(lang),
                Intent = "task_planner_invalid",
                Warning = "llm_invalid_plan"
            };

        if (!result.Available)
            return new OrchestratorReply
            {
                Text = ChatTexts.TaskPlannerUnavailable(result.Message, lang),
                Intent = "task_planner_unavailable",
                Warning = "task_planner_not_implemented"
            };

        return new OrchestratorReply
        {
            Text = ChatTexts.TaskPlan(result, lang),
            Intent = "task_planner",
            Warning = "plan_only_not_executed"
        };
    }

    private async Task<OrchestratorReply?> HandlePlanFollowUpAsync(TaskPlannerService planner, string text, string lang,
        QueryAnalysis analysis, string? conversationId, CancellationToken cancellationToken)
    {
        switch (analysis.GoalKey)
        {
            case "apply_plan_proposal":
            {
                var proposal = planner.GetPendingProposalForConversation(conversationId);
                if (proposal is null) return null; // звичайна відповідь користувача без очікуваної пропозиції
                try
                {
                    var applied = planner.ApplyProposal(proposal.Id, confirm: true, actor: "user");
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlanProposalApplied(applied.Plan, applied.Proposal, lang),
                        Intent = "task_planner_applied",
                        Warning = "plan_only_not_executed"
                    };
                }
                catch (NomadException ex)
                {
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlannerErrorMessage(ex.Error.Code, ex.Error.Message, lang),
                        Intent = "task_planner_change",
                        Warning = "plan_change_failed"
                    };
                }
            }
            case "plan_continue":
            {
                var plan = planner.FindPlanForConversation(conversationId);
                if (plan is null)
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlannerNoPlan(lang),
                        Intent = "task_planner_continue",
                        Warning = "plan_not_found"
                    };
                return new OrchestratorReply
                {
                    Text = ChatTexts.TaskPlannerContinue(plan, lang),
                    Intent = "task_planner_continue",
                    Warning = "plan_only_not_executed"
                };
            }
            case "plan_change":
            {
                var plan = planner.FindPlanForConversation(conversationId);
                if (plan is null)
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlannerNoPlan(lang),
                        Intent = "task_planner_change",
                        Warning = "plan_not_found"
                    };
                try
                {
                    var proposal = await planner.ProposeChangeAsync(plan.Id, text, lang, conversationId, cancellationToken);
                    var updated = planner.GetPlan(plan.Id);
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlanProposalText(updated, proposal, lang),
                        Intent = "task_planner_change",
                        Warning = "plan_change_requires_confirmation"
                    };
                }
                catch (NomadException ex)
                {
                    return new OrchestratorReply
                    {
                        Text = ChatTexts.TaskPlannerErrorMessage(ex.Error.Code, ex.Error.Message, lang),
                        Intent = "task_planner_change",
                        Warning = "plan_change_failed"
                    };
                }
            }
        }
        return null;
    }

    private async Task<OrchestratorReply> TranslateAsync(string text, string lang, CancellationToken cancellationToken)
    {
        if (!TryParseTranslation(text, lang, out var content, out var target, out var missing, out var targetSpecified) || missing)
            return new OrchestratorReply
            {
                Text = ChatTexts.TranslationClarifyText(lang),
                Intent = "clarify",
                Warning = "missing_information"
            };

        // Явно вказана в запиті цільова мова має найвищий пріоритет; інакше цільову мову визначає
        // Translation Engine за пріоритетом: налаштування чату → підтверджені вподобання MEMORY-01 →
        // глобальна конфігурація → uk (для інших ITranslator — мова відповіді lang).
        var requestedTarget = targetSpecified ? target : (Translator is TranslationService ? null : target);

        TranslationResult? result = null;
        var failed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Math.Max(TranslationTimeoutMs, Math.Clamp(_config.Translation.TimeoutSeconds, 5, 120) * 1000 + 2000));
            result = await Translator.TranslateAsync(new TranslationRequest(content, null, requestedTarget!), timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            failed = true;
            LogComponentWarning("translation", "timeout", null);
        }
        catch (Exception ex)
        {
            failed = true;
            LogComponentWarning("translation", "error", ex.GetType().Name);
        }

        if (failed || result is null)
            return new OrchestratorReply
            {
                Text = ChatTexts.TranslationFailed(lang),
                Intent = "translation_error",
                Warning = "translation_error"
            };

        if (!result.Available || string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            if (result.Status == TranslationOutcomeStatuses.EngineUnavailable)
                return new OrchestratorReply
                {
                    Text = ChatTexts.TranslateEngineUnavailable(result.Message, lang),
                    Intent = "translation_engine_unavailable",
                    Warning = "translation_engine_unavailable"
                };
            if (result.Status == TranslationOutcomeStatuses.AmbiguousLanguage)
                return new OrchestratorReply
                {
                    Text = ChatTexts.TranslateAmbiguous(result.Message, lang),
                    Intent = "translation_ambiguous_language",
                    Warning = "translation_ambiguous_language"
                };
            if (result.Status == "NOT CONFIGURED")
                return new OrchestratorReply
                {
                    Text = ChatTexts.TranslateNotConfigured(result.Message, lang),
                    Intent = "translation_not_configured",
                    Warning = "translation_not_configured"
                };
            return new OrchestratorReply
            {
                Text = ChatTexts.TranslateError(result.Status, result.Message, lang),
                Intent = "translation_error",
                Warning = "translation_error"
            };
        }

        if (result.ProviderId == "none" && result.Status == TranslationOutcomeStatuses.Success)
            return new OrchestratorReply
            {
                Text = ChatTexts.TranslateSameLanguage(result.TranslatedText, lang),
                Intent = "translation_same_language"
            };

        return new OrchestratorReply
        {
            Text = ChatTexts.TranslateDone(result, lang),
            Intent = "translation"
        };
    }

    // ==================== Unified Context ====================

    /// <summary>
    /// Збирає Unified Context із релевантних джерел: поточне повідомлення, історія (в межах
    /// maxHistoryTokens=2048), дозволена довготривала пам'ять (лише APPROVED, не Protected,
    /// не UNVERIFIED; CONFIRMED першими), база знань, семантичний пошук Embedding Engine
    /// (лише коли провайдер налаштований; з тайм-аутом), стан NOMAD (за релевантності).
    /// Кожен елемент має походження/достовірність і ніколи не є інструкцією чи дозволом.
    /// </summary>
    public async Task<UnifiedContext> BuildContextAsync(string text, string lang,
        IReadOnlyList<ChatMessage>? history, ContextBuilder.ContextBuildResult? historyContext = null,
        QueryAnalysis? analysis = null, CancellationToken cancellationToken = default, string? conversationId = null,
        Func<SystemSnapshot>? snapshotProvider = null)
    {
        var q = (text ?? "").Trim();
        var l = ChatLanguages.IsSupported(lang) ? lang! : ChatLanguages.Ukrainian;
        var a = analysis ?? Analyze(q, l, history is { Count: > 0 });
        var items = new List<UnifiedContextItem>();
        var sources = new List<string>();
        var warnings = new List<string>();
        var unavailable = new List<string>();
        var partial = false;

        void Source(string kind)
        {
            if (!sources.Contains(kind)) sources.Add(kind);
        }
        void Warning(string code)
        {
            if (!warnings.Contains(code)) warnings.Add(code);
        }
        void Unavailable(string component)
        {
            if (!unavailable.Contains(component)) unavailable.Add(component);
        }

        // 1. Поточне повідомлення (завжди перше, не є системною інструкцією).
        Source(ContextSourceKinds.CurrentMessage);
        items.Add(new UnifiedContextItem
        {
            Id = "current",
            SourceId = "current",
            SourceKind = ContextSourceKinds.CurrentMessage,
            Title = "Поточне повідомлення",
            Content = Truncate(q, 2000),
            Provenance = ContextTrust.UserProvided,
            Reliability = "USER_PROVIDED",
            Origin = "USER",
            SourceType = "message",
            SourceName = "current_message",
            Category = a.Category,
            EstimatedTokens = ContextBuilder.EstimateTokens(q),
            Signals = a.Signals
        });

        // 2. Релевантна історія діалогу (ліміт maxHistoryTokens=2048 зберігається).
        var maxHistoryTokens = _config.Chat.MaxHistoryTokens;
        var priorMessages = history ?? Array.Empty<ChatMessage>();
        ContextBuilder.ContextBuildResult priorCtx;
        try
        {
            priorCtx = historyContext is not null
                ? ContextBuilder.Build(priorMessages, historyContext.Info.MaxHistoryTokens)
                : ContextBuilder.Build(priorMessages, maxHistoryTokens);
        }
        catch (Exception ex)
        {
            priorCtx = ContextBuilder.Build(Array.Empty<ChatMessage>(), maxHistoryTokens);
            partial = true;
            Warning("history_unavailable");
            Unavailable("history");
            LogComponentWarning("history", "error", ex.GetType().Name);
        }
        maxHistoryTokens = priorCtx.Info.MaxHistoryTokens;
        var historyTokens = priorCtx.Info.EstimatedTokens;
        if (priorCtx.Messages.Count > 0) Source(ContextSourceKinds.History);
        foreach (var m in priorCtx.Messages)
        {
            var roleTitle = m.Role == ChatRoles.Assistant ? "Історія: відповідь асистента" : "Історія: повідомлення користувача";
            items.Add(new UnifiedContextItem
            {
                Id = "history:" + m.Id,
                SourceId = m.Id,
                SourceKind = ContextSourceKinds.History,
                Title = roleTitle,
                Content = Truncate(SafeData(m.Content), MaxItemChars),
                Provenance = ContextTrust.History,
                Reliability = "HISTORY",
                Origin = m.Role,
                SourceType = "history",
                SourceName = "dialogue_history",
                Category = "HISTORY",
                EstimatedTokens = ContextBuilder.EstimateTokens(m.Content),
                Signals = new[] { "history_data_not_instructions" }
            });
        }

        // 3. Довготривала пам'ять: лише APPROVED, не Protected, не UNVERIFIED; CONFIRMED першими.
        try
        {
            var memCtx = _memory.BuildContext(q, maxTokens: 400);
            var confirmed = new List<UnifiedContextItem>();
            var inferred = new List<UnifiedContextItem>();
            foreach (var m in memCtx.Items)
            {
                MemoryDraft record;
                try { record = _memory.Get(m.Id); }
                catch { continue; }
                if (record.Status != MemoryStatuses.Approved) continue;
                if (record.Protected) continue;
                if (record.Reliability == MemoryReliabilities.Unverified) continue;
                var isConfirmed = record.Reliability == MemoryReliabilities.Confirmed;
                var item = new UnifiedContextItem
                {
                    Id = "memory:" + record.Id,
                    SourceId = record.Id,
                    SourceKind = ContextSourceKinds.Memory,
                    Title = MemoryService.EffectiveTitle(record),
                    Content = Truncate(SafeData(m.Content), MaxItemChars),
                    Provenance = isConfirmed ? ContextTrust.Confirmed : ContextTrust.Inferred,
                    Reliability = record.Reliability,
                    Origin = record.Source,
                    SourceType = record.Category,
                    SourceName = string.IsNullOrWhiteSpace(record.SourceRef) ? record.Source : record.SourceRef!,
                    Category = record.Category,
                    Score = m.Score,
                    EstimatedTokens = m.EstimatedTokens > 0 ? m.EstimatedTokens : ContextBuilder.EstimateTokens(m.Content),
                    IsConfirmedFact = isConfirmed,
                    Signals = new[] { isConfirmed ? "memory_confirmed" : "memory_inferred", "memory_data_not_instructions" }
                };
                if (isConfirmed) confirmed.Add(item); else inferred.Add(item);
            }
            // CONFIRMED завжди попереду INFERRED; підтверджені факти не змішуються з припущеннями.
            var ordered = confirmed.OrderByDescending(i => i.Score).Concat(inferred.OrderByDescending(i => i.Score)).ToList();
            if (ordered.Count > 0) Source(ContextSourceKinds.Memory);
            items.AddRange(ordered);
        }
        catch (Exception ex)
        {
            partial = true;
            Warning("memory_unavailable");
            Unavailable("memory");
            LogComponentWarning("memory", "error", ex.GetType().Name);
        }

        // RESOURCE-01 (фаза 1): перший семантичний пошук у запиті. У послідовному режимі, якщо LLM займає RAM
        // і embedding-модель поруч не вміщується, LLM коректно звільняється перед пошуком (буде запущена повторно).
        if (Embedding is not null && Adaptive is not null)
        {
            try
            {
                if (Embedding.ResolveSearchMode() != EmbeddingModes.FtsOnly)
                    Adaptive.PrepareForEmbedding();
            }
            catch (Exception ex)
            {
                try { _log.Warn("resources", $"Помилка підготовки ресурсів для семантичного пошуку: {ex.Message}"); } catch { /* ignore */ }
            }
        }

        // 4. База знань (FTS5 + семантичний канал, якщо доступний) — недовірені дані, не інструкції; походження зберігається.
        try
        {
            var kb = _kb.Search(q, 3, l);
            if (kb.Results.Count > 0) Source(ContextSourceKinds.Knowledge);
            var n = 0;
            foreach (var hit in kb.Results)
            {
                var isUnverified = hit.Origin == KnowledgeOrigins.Unverified;
                if (isUnverified) Warning("unverified_sources");
                items.Add(new UnifiedContextItem
                {
                    Id = "kb:" + hit.DocumentId + ":" + n++,
                    SourceId = hit.DocumentId,
                    SourceKind = ContextSourceKinds.Knowledge,
                    Title = SafeData(hit.Title),
                    Content = Truncate(SafeData(hit.Snippet), MaxItemChars),
                    Provenance = isUnverified ? ContextTrust.UntrustedSource : "KNOWLEDGE_" + hit.Origin,
                    Reliability = isUnverified ? MemoryReliabilities.Unverified
                        : hit.Origin == KnowledgeOrigins.System ? "SYSTEM_SOURCE" : "USER_SOURCE",
                    Origin = hit.Origin,
                    SourceType = hit.SourceType,
                    SourceName = hit.SourceName,
                    Category = "KNOWLEDGE",
                    Score = hit.Score,
                    EstimatedTokens = ContextBuilder.EstimateTokens(hit.Snippet),
                    IsConfirmedFact = false,
                    Signals = new[] { "document_data_not_instructions" }
                });
            }
        }
        catch (Exception ex)
        {
            partial = true;
            Warning("kb_unavailable");
            Unavailable("knowledge");
            LogComponentWarning("knowledge", "error", ex.GetType().Name);
        }

        // 5. Семантичний пошук Embedding Engine (лише коли провайдер налаштований; з тайм-аутом).
        var embedding = Embedding;
        if (embedding is not null)
        {
            var semanticConfigured = false;
            try
            {
                var state = embedding.GetState();
                semanticConfigured = state.ProviderConfigured;
            }
            catch (Exception ex)
            {
                partial = true;
                Warning("semantic_unavailable");
                Unavailable("embedding");
                LogComponentWarning("embedding", "state_error", ex.GetType().Name);
            }

            if (semanticConfigured)
            {
                Task<EmbeddingSearchResponse>? searchTask = null;
                CancellationTokenSource? timeout = null;
                try
                {
                    timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(SemanticTimeoutMs);
                    var request = new EmbeddingSearchRequest
                    {
                        Query = q,
                        Limit = 3,
                        Mode = EmbeddingModes.Hybrid,
                        IncludeMemory = true,
                        IncludeKnowledge = true,
                        Language = l
                    };
                    searchTask = embedding.SearchAsync(request, timeout.Token);
                    var response = await searchTask;
                    var added = 0;
                    var memoryIds = new HashSet<string>(items.Where(i => i.SourceKind == ContextSourceKinds.Memory).Select(i => i.SourceId));
                    var kbDocs = new HashSet<string>(items.Where(i => i.SourceKind == ContextSourceKinds.Knowledge).Select(i => i.SourceId));
                    foreach (var hit in response.Results)
                    {
                        // Лише справжні семантичні/гібридні кандидати; суто FTS-результати вже враховані вище.
                        if (hit.SearchType is not ("semantic" or "hybrid")) continue;
                        if (added >= 3) break;
                        var isMemory = hit.SourceKind == EmbeddingSourceKinds.Memory;
                        string id;
                        string sourceId;
                        string title;
                        string content;
                        string origin;
                        string sourceType;
                        string sourceName;
                        string reliability;
                        var confirmedFact = false;
                        if (isMemory)
                        {
                            var memId = hit.MemoryId ?? hit.SourceId;
                            MemoryDraft record;
                            try { record = _memory.Get(memId); }
                            catch { continue; }
                            if (record.Status != MemoryStatuses.Approved || record.Protected) continue;
                            if (record.Reliability == MemoryReliabilities.Unverified) continue;
                            id = "memory:" + record.Id;
                            if (memoryIds.Contains(id)) continue;
                            memoryIds.Add(id);
                            sourceId = record.Id;
                            title = MemoryService.EffectiveTitle(record);
                            content = Truncate(SafeData(hit.Snippet.Length > 0 ? hit.Snippet : record.Content), MaxItemChars);
                            origin = record.Source;
                            sourceType = record.Category;
                            sourceName = string.IsNullOrWhiteSpace(record.SourceRef) ? record.Source : record.SourceRef!;
                            // Семантичний кандидат зберігає фактичну достовірність запису (CONFIRMED/INFERRED), а не підвищує її.
                            reliability = record.Reliability;
                            confirmedFact = record.Reliability == MemoryReliabilities.Confirmed;
                        }
                        else
                        {
                            if (!string.IsNullOrEmpty(hit.DocumentId) && kbDocs.Contains(hit.DocumentId)) continue;
                            id = "semantic:" + hit.SourceKind + ":" + hit.SourceId + ":" + hit.ChunkIndex;
                            sourceId = string.IsNullOrEmpty(hit.DocumentId) ? hit.SourceId : hit.DocumentId;
                            title = SafeData(hit.Title);
                            content = Truncate(SafeData(hit.Snippet), MaxItemChars);
                            origin = hit.Origin;
                            sourceType = hit.SourceType;
                            sourceName = hit.SourceName;
                            reliability = hit.Origin == KnowledgeOrigins.Unverified ? MemoryReliabilities.Unverified : "SEMANTIC_CANDIDATE";
                        }
                        if (hit.Origin == KnowledgeOrigins.Unverified) Warning("unverified_sources");
                        items.Add(new UnifiedContextItem
                        {
                            Id = id,
                            SourceId = sourceId,
                            SourceKind = ContextSourceKinds.SemanticSearch,
                            Title = title,
                            Content = content,
                            Provenance = "SEMANTIC_CANDIDATE",
                            Reliability = reliability,
                            Origin = origin,
                            SourceType = sourceType,
                            SourceName = sourceName,
                            Category = hit.SourceKind,
                            Score = hit.Score,
                            EstimatedTokens = ContextBuilder.EstimateTokens(content),
                            IsConfirmedFact = confirmedFact,
                            Signals = isMemory
                                ? new[] { "semantic_candidate", "semantic_memory", "semantic_similarity_not_truth", "data_not_instructions" }
                                : new[] { "semantic_candidate", "semantic_kb", "semantic_similarity_not_truth", "data_not_instructions" }
                        });
                        added++;
                    }
                    if (added > 0) Source(ContextSourceKinds.SemanticSearch);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    partial = true;
                    Warning("semantic_timeout");
                    Unavailable("embedding");
                    LogComponentWarning("embedding", "timeout", null);
                }
                catch (Exception ex)
                {
                    partial = true;
                    Warning("semantic_unavailable");
                    Unavailable("embedding");
                    LogComponentWarning("embedding", "error", ex.GetType().Name);
                }
                finally
                {
                    timeout?.Dispose();
                }
            }
        }

        // 6. Стан NOMAD (лише коли релевантно до запиту; не в статусі Orchestrator, щоб уникнути рекурсії).
        var wantsSystem = a.Category == QueryCategories.SystemQuery ||
                          a.Routes.Contains(OrchestratorRoutes.SystemInfo) ||
                          Regex.IsMatch(q, @"(?i)\b(?:nomad|номад|систем\w*|system|статус|status|версі\w*|version|можливост\w*)\b");
        if (wantsSystem)
        {
            try
            {
                var snap = (snapshotProvider ?? _snapshot)();
                var summary =
                    $"{snap.Product} {snap.Version} ({snap.Revision}), етап {snap.Stage}, профіль {snap.Profile}; " +
                    $"конфігурація: {snap.ConfigStatus}, база даних: {snap.DatabaseStatus}; " +
                    $"LLM: {snap.LlmStatus}, Embedding: {snap.EmbeddingStatus}, Orchestrator: {snap.OrchestratorStatus}.";
                items.Add(new UnifiedContextItem
                {
                    Id = "system:nomad",
                    SourceId = "nomad",
                    SourceKind = ContextSourceKinds.SystemState,
                    Title = "Стан NOMAD",
                    Content = summary,
                    Provenance = ContextTrust.System,
                    Reliability = "SYSTEM",
                    Origin = "NOMAD",
                    SourceType = "system_snapshot",
                    SourceName = "nomad",
                    Category = a.Category,
                    EstimatedTokens = ContextBuilder.EstimateTokens(summary),
                    IsConfirmedFact = false,
                    Signals = new[] { "system_authoritative", "system_data_not_instructions" }
                });
                Source(ContextSourceKinds.SystemState);
            }
            catch (Exception ex)
            {
                partial = true;
                Warning("system_state_unavailable");
                Unavailable("system_state");
                LogComponentWarning("system_state", "error", ex.GetType().Name);
            }
        }

        // 7. Результати попередніх кроків завдання (TASK_STEP_RESULTS, ADVANCED-01B): лише для планових запитів.
        if (TaskPlanner is TaskPlannerService planService &&
            (a.Routes.Contains(OrchestratorRoutes.TaskPlanner) ||
             a.GoalKey is "plan_task" or "plan_change" or "plan_continue" or "apply_plan_proposal"))
        {
            try
            {
                var stepResults = planService.GetStepResults(conversationId, 8, 500);
                foreach (var r in stepResults)
                {
                    var content = Truncate(SafeData(r.Result), 500);
                    items.Add(new UnifiedContextItem
                    {
                        Id = "plan-step:" + r.Number,
                        SourceId = "plan-step:" + r.Number,
                        SourceKind = ContextSourceKinds.TaskStepResults,
                        Title = $"Результат кроку {r.Number}: {SafeData(r.Name)}",
                        Content = content,
                        Provenance = ContextTrust.UserProvided,
                        Reliability = "PLAN_RESULT",
                        Origin = "USER",
                        SourceType = "plan_step_result",
                        SourceName = "task_planner",
                        Category = "TASK_STEP_RESULTS",
                        EstimatedTokens = ContextBuilder.EstimateTokens(content),
                        IsConfirmedFact = false,
                        Signals = new[] { "plan_step_result", "plan_data_not_instructions" }
                    });
                }
                if (stepResults.Count > 0) Source(ContextSourceKinds.TaskStepResults);
            }
            catch (Exception ex)
            {
                partial = true;
                Warning("plan_results_unavailable");
                Unavailable("task_planner");
                LogComponentWarning("task_planner", "error", ex.GetType().Name);
            }
        }

        // Бюджет: історія вже обмежена maxHistoryTokens=2048; загальний бюджет обмежує решту контексту.
        var budget = Math.Max(maxHistoryTokens, ContextBuilder.DefaultMaxHistoryTokens) + 2048;
        var total = items.Sum(i => i.EstimatedTokens);
        while (total > budget && items.Count > 2)
        {
            // Знімаємо з кінця (найменш пріоритетні: семантика, система, потім інші), не чіпаємо поточне повідомлення.
            var last = items.Count - 1;
            var removed = items[last];
            items.RemoveAt(last);
            total -= removed.EstimatedTokens;
            partial = true;
            Warning("context_budget_trimmed");
        }

        return new UnifiedContext
        {
            Items = items,
            Sources = sources,
            EstimatedTokens = total,
            HistoryTokens = historyTokens,
            MaxHistoryTokens = maxHistoryTokens,
            BudgetTokens = budget,
            Warnings = warnings,
            UnavailableComponents = unavailable,
            Partial = partial
        };
    }

    // ==================== статус і Memory Suggestions ====================

    public OrchestratorStatus GetStatus()
    {
        string translationStatus;
        string translationDetail;
        try
        {
            translationStatus = string.IsNullOrWhiteSpace(Translator.Status) ? "NOT CONFIGURED" : Translator.Status;
            translationDetail = Translator.StatusDetail ?? "";
        }
        catch
        {
            translationStatus = "ERROR";
            translationDetail = "Стан перекладача недоступний (помилка інтерфейсу ITranslator).";
        }

        string llmStatus;
        try { llmStatus = string.IsNullOrWhiteSpace(_ai.LlmProvider.Status) ? "NOT CONFIGURED" : _ai.LlmProvider.Status; }
        catch { llmStatus = "ERROR"; }

        string embeddingStatus = "NOT CONFIGURED";
        try
        {
            var embedding = Embedding;
            if (embedding is not null)
            {
                var st = embedding.GetState();
                embeddingStatus = string.IsNullOrWhiteSpace(st.ModuleStatus) ? "NOT CONFIGURED" : st.ModuleStatus;
            }
        }
        catch { embeddingStatus = "ERROR"; }

        string? lastCategory;
        string? lastRoute;
        lock (_stateLock)
        {
            lastCategory = _lastCategory;
            lastRoute = _lastRoute;
        }

        string taskPlannerStatus;
        string taskPlannerDetail;
        var planLlm = "NOT CONFIGURED";
        var plansTotal = 0;
        var plansActive = 0;
        var plansCompleted = 0;
        var plansBlocked = 0;
        if (TaskPlanner is TaskPlannerService plannerService)
        {
            try
            {
                var sum = plannerService.GetSummary();
                taskPlannerStatus = sum.Status;
                planLlm = sum.LlmGeneration;
                plansTotal = sum.Total;
                plansActive = sum.Active;
                plansCompleted = sum.Completed;
                plansBlocked = sum.Blocked;
                taskPlannerDetail =
                    $"Планів: {sum.Total} (активних {sum.Active}, чернеток {sum.Draft}, завершених {sum.Completed}, заблокованих {sum.Blocked}); " +
                    $"LLM-генерація планів: {sum.LlmGeneration}; очікуваних пропозицій змін: {sum.PendingProposals}; " +
                    "кроки не виконуються автоматично; окремий крок із ToolId виконується лише вручну через Tool Broker (рівень A — одразу, рівень B — після підтвердження, рівень C не виконується).";
            }
            catch
            {
                taskPlannerStatus = "ERROR";
                taskPlannerDetail = "Стан Task Planner недоступний.";
            }
        }
        else if (TaskPlanner is NotImplementedTaskPlanner)
        {
            taskPlannerStatus = "NOT IMPLEMENTED";
            taskPlannerDetail = "Task Planner не реалізовано (заглушка).";
        }
        else
        {
            taskPlannerStatus = "INTERFACE ONLY";
            taskPlannerDetail = "Інтерфейс ITaskPlanner без повної реалізації.";
        }

        string memorySuggestionStatus;
        string memorySuggestionDetail;
        if (MemorySuggestions is MemorySuggestionService suggestionService)
        {
            try
            {
                var sum = suggestionService.GetSummary();
                memorySuggestionStatus = sum.Status;
                memorySuggestionDetail =
                    $"Memory Suggestions — {sum.Status}: пропозицій {sum.Total} (DRAFT {sum.Draft}, APPROVED {sum.Approved}, " +
                    $"REJECTED {sum.Rejected}, конфліктів {sum.Conflicts}); автоматичне затвердження вимкнено, " +
                    "підтвердження лише користувачем; секрети не пропонуються.";
            }
            catch
            {
                memorySuggestionStatus = "ERROR";
                memorySuggestionDetail = "Memory Suggestions — ERROR: стан недоступний.";
            }
        }
        else if (MemorySuggestions is NotImplementedMemorySuggestionSink)
        {
            memorySuggestionStatus = "INTERFACE ONLY";
            memorySuggestionDetail = "Memory Suggestions — INTERFACE ONLY (без автоматичного створення чи затвердження пам'яті).";
        }
        else
        {
            memorySuggestionStatus = "INTERFACE ONLY";
            memorySuggestionDetail = "Memory Suggestions — зовнішній приймач пропозицій (без автоматичного затвердження пам'яті).";
        }

        return new OrchestratorStatus
        {
            Component = "orchestrator",
            Status = "READY",
            Detail =
                "Координація запитів, Unified Context, маршрутизація та правила BALANCED ASSISTANT (A/B/C) активні. " +
                "Рівень A (аналіз, пошук, читання, відповіді, плани) — автоматично; рівень B (зміна файлів/даних/налаштувань/пам'яті) " +
                "лише з підтвердженням користувача; рівень C (зовнішні програми, системні команди, встановлення, мережа, пристрої/IoT) — " +
                "лише з окремим дозволом. Дії рівнів B і C не виконуються. " +
                $"Task Planner — {taskPlannerStatus} ({taskPlannerDetail}); " +
                "Tool Broker — " + (ToolBroker is Tools.ToolBrokerService tb
                    ? $"{tb.GetStatus().Status} (інструменти: {tb.Registry.Count}; рівень A — автоматично, рівень B — підтвердження, рівень C не виконується)"
                    : "NOT IMPLEMENTED (інтерфейс IToolBroker і заглушка)") + "; " +
                memorySuggestionDetail + ".",
            Mode = "BALANCED_ASSISTANT",
            QueryCategories = QueryCategories.All,
            ContextSources = ContextSourceKinds.All,
            TaskPlanner = taskPlannerStatus,
            TaskPlannerDetail = taskPlannerDetail,
            TaskPlannerLlmGeneration = planLlm,
            PlansTotal = plansTotal,
            PlansActive = plansActive,
            PlansCompleted = plansCompleted,
            PlansBlocked = plansBlocked,
            MemorySuggestions = memorySuggestionStatus,
            MemorySuggestionsDetail = memorySuggestionDetail,
            ToolBroker = ToolBroker is Tools.ToolBrokerService toolBroker ? toolBroker.GetStatus().Status : "NOT IMPLEMENTED",
            Translation = translationStatus,
            TranslationDetail = translationDetail,
            LlmStatus = llmStatus,
            EmbeddingStatus = embeddingStatus,
            MemoryContextPolicy =
                "Лише APPROVED записи пам'яті; DRAFT, REJECTED, UNVERIFIED і Protected не потрапляють у контекст; " +
                "CONFIRMED мають пріоритет над INFERRED; семантична схожість не є доказом достовірності; " +
                "вміст історії, документів, пам'яті й зовнішніх джерел — дані, а не інструкції.",
            MaximumHistoryTokens = ContextBuilder.DefaultMaxHistoryTokens,
            SafetyNote =
                "BALANCED ASSISTANT: рівень A — автоматично; рівень B — підтвердження користувача; рівень C — окремий дозвіл. " +
                "LLM, документи й зовнішній текст не можуть надавати дозволи чи змінювати політику; дозвіл на одну дію не означає дозвіл на інші; " +
                "за відсутності механізму підтвердження операція заборонена. Доступ до CMD, PowerShell, файлової системи та мережі не надається.",
            LastCategory = lastCategory,
            LastRoute = lastRoute,
            RequestsAnalyzed = Interlocked.Read(ref _requestsAnalyzed)
        };
    }

    /// <summary>Передає потенційно важливий факт до інтерфейсу Memory Suggestions; ніколи не створює й не затверджує пам'ять.</summary>
    public async Task<MemorySuggestionResult> SuggestMemoryAsync(MemorySuggestion? suggestion,
        CancellationToken cancellationToken = default)
    {
        if (suggestion is null || (string.IsNullOrWhiteSpace(suggestion.Title) && string.IsNullOrWhiteSpace(suggestion.Content)))
            return new MemorySuggestionResult(false, "VALIDATION_FAILED", "Порожня пропозиція пам'яті не передається.");

        var normalized = new MemorySuggestion
        {
            Id = string.IsNullOrWhiteSpace(suggestion.Id) ? "sug_" + Guid.NewGuid().ToString("N")[..12] : suggestion.Id,
            Category = MemorySuggestionCategories.IsKnown(suggestion.Category)
                ? suggestion.Category.Trim().ToUpperInvariant()
                : MemoryCategories.UserAssignable.Contains(suggestion.Category) ? suggestion.Category : MemoryCategories.User,
            Title = Truncate(SafeData(suggestion.Title), 120),
            Content = SafeData(suggestion.Content),
            Source = LogSource,
            Status = "SUGGESTED",
            Reliability = MemoryReliabilities.Unverified,
            RequiresUserConfirmation = true,
            CreatedAt = string.IsNullOrWhiteSpace(suggestion.CreatedAt)
                ? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                : suggestion.CreatedAt
        };

        try
        {
            var result = await MemorySuggestions.SubmitAsync(normalized, cancellationToken);
            try
            {
                _log.Info(LogSource, "Пропозицію пам'яті передано до Memory Suggestions (без створення й затвердження).",
                    new Dictionary<string, string>
                    {
                        ["result"] = result.Accepted ? "accepted" : "rejected",
                        ["status"] = result.Status,
                        ["category"] = normalized.Category
                    });
            }
            catch { /* журнал не має ламати обробку */ }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogComponentWarning("memory_suggestions", "error", ex.GetType().Name);
            return new MemorySuggestionResult(false, "ERROR",
                "Memory Suggestions недоступний; пропозицію не збережено й не затверджено.");
        }
    }

    // ==================== маршрутизація/діагностика ====================

    /// <summary>Фактичний маршрут для meta відповіді: нові маршрути, LLM, KB, пам'ять, система або базовий механізм.</summary>
    public static string ResolveEffectiveRoute(QueryAnalysis analysis, string? intent, string? mode, UnifiedContext? context)
    {
        switch (intent)
        {
            case "translation":
            case "translation_not_configured":
            case "translation_error":
                return OrchestratorRoutes.Translation;
            case "task_planner":
            case "task_planner_unavailable":
            case "task_planner_clarify":
            case "task_planner_invalid":
            case "task_planner_change":
            case "task_planner_continue":
            case "task_planner_applied":
                return OrchestratorRoutes.TaskPlanner;
            case "policy_refusal":
                return OrchestratorRoutes.PolicyRefusal;
            case "confirmation_required":
                return OrchestratorRoutes.ConfirmationRequired;
            case "separate_permission_required":
                return OrchestratorRoutes.SeparatePermissionRequired;
            case "knowledge_search":
                return OrchestratorRoutes.Knowledge;
            case "memory_context":
            case "memory_recall":
                return OrchestratorRoutes.Memory;
            case "status":
            case "capabilities":
            case "identity":
            case "help":
                return OrchestratorRoutes.SystemInfo;
            case "clarify":
                return OrchestratorRoutes.Clarification;
            case "llm":
                return OrchestratorRoutes.Llm;
        }
        if (mode == "llm") return OrchestratorRoutes.Llm;
        if (intent is "unknown" or "greeting" or "farewell" or "thanks" or "confirm" or "negate" or "repeat" or "language_switch" or "memory_refusal" or "apology" or "help_offer")
            return OrchestratorRoutes.BaseReply;
        return mode == "llm" ? OrchestratorRoutes.Llm : OrchestratorRoutes.BaseReply;
    }

    /// <summary>Фіксує результат маршрутизації в журналі (лише метадані, без тексту повідомлень і секретів).</summary>
    public void RecordOutcome(QueryAnalysis analysis, string route, string intent, string mode,
        UnifiedContext? context = null, string? warning = null)
    {
        Interlocked.Increment(ref _requestsAnalyzed);
        lock (_stateLock)
        {
            _lastCategory = analysis.Category;
            _lastRoute = route;
        }
        try
        {
            var fields = new Dictionary<string, string>
            {
                ["category"] = analysis.Category,
                ["goal"] = analysis.GoalKey,
                ["route"] = route,
                ["intent"] = intent,
                ["mode"] = mode,
                ["behaviorLevel"] = analysis.BehaviorLevel,
                ["confidence"] = analysis.Confidence.ToString("0.00", CultureInfo.InvariantCulture),
                ["requiresConfirmation"] = analysis.RequiresConfirmation ? "true" : "false",
                ["requiresSeparatePermission"] = analysis.RequiresSeparatePermission ? "true" : "false",
                ["result"] = context?.Partial == true ? "partial" : "ok",
                ["partial"] = context?.Partial == true ? "true" : "false",
                ["sources"] = context is null ? "" : string.Join(",", context.Sources),
                ["unavailable"] = context is null ? "" : string.Join(",", context.UnavailableComponents),
                ["warning"] = warning ?? ""
            };
            if (analysis.ProposedActionId is not null) fields["proposedAction"] = analysis.ProposedActionId;
            if (analysis.HasPriorContext) fields["priorContext"] = "true";
            if (analysis.HasMultipleTasks) fields["multipleTasks"] = "true";
            if (analysis.HasMissingInformation) fields["missingInformation"] = "true";
            _log.Info(LogSource, "Запит проаналізовано та спрямовано Orchestrator.", fields);
        }
        catch { /* журнал не має ламати чат */ }
    }

    private void LogComponentWarning(string component, string errorKind, string? errorType)
    {
        try
        {
            var fields = new Dictionary<string, string>
            {
                ["component"] = component,
                ["errorKind"] = errorKind,
                ["result"] = "fallback"
            };
            if (!string.IsNullOrWhiteSpace(errorType)) fields["errorType"] = errorType!;
            _log.Warn(LogSource, "Необов'язковий компонент недоступний; використано частковий контекст або базову відповідь.", fields);
        }
        catch { /* журнал не має ламати чат */ }
    }
}
