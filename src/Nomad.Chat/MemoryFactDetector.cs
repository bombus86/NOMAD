using System.Text.RegularExpressions;
using Nomad.Core.Security;

namespace Nomad.Chat;

/// <summary>Один виявлений потенційно важливий факт (ще не пропозиція в БД).</summary>
public sealed record DetectedFact
{
    public string Content { get; init; } = "";
    public string Category { get; init; } = MemorySuggestionCategories.Profile;
    public string Confidence { get; init; } = MemoryConfidenceLevels.Medium;
    public double Score { get; init; }
    public string Reason { get; init; } = "";
    public string SourceSentence { get; init; } = "";
    public string Language { get; init; } = "uk";
}

public sealed class DetectionResult
{
    public IReadOnlyList<DetectedFact> Facts { get; init; } = Array.Empty<DetectedFact>();
    public bool PrivacyBlocked { get; init; }
    public string? PrivacyReason { get; init; }
    public string? SkipReason { get; init; }
    public string Language { get; init; } = "uk";
}

/// <summary>
/// Базовий детектор фактів NOMAD MEMORY SUGGESTIONS (ADVANCED-01C §7): детерміновані правила й шаблони
/// для української, російської та англійської мов. Працює локально, без LLM, GPU і мережі.
/// Наявність маркера сама по собі недостатня: перевіряються зміст, заперечення, питання, цитати,
/// сторонні особи, секрети, відмови та службові повідомлення.
/// </summary>
public static class MemoryFactDetector
{
    public const int MaxAnalyzeChars = 4000;
    public const int MaxContentChars = 500;
    public const int MaxFactsPerMessage = 2;

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly SecretRedactor Redactor = new();

    // ---------- конфіденційність (перевіряється до створення пропозиції) ----------
    private static readonly Regex SecretKeyword = new(
        @"(?i)\b(?:пароль|пароля|паролі|паролем|паролів|password|passwd|pwd|passcode|pin|pin-?код|пін|пін-?код|токен|токена|токени|токенів|token|access[_-]?token|refresh[_-]?token|api[_-]?key|apikey|api[_-]?ключ|секретний\s+ключ|секретный\s+ключ|secret[_-]?key|private[\s_-]?key|приватний\s+ключ|приватный\s+ключ|seed[\s_-]?phrase|seed-?фраз\w*|passphrase|2fa|mfa|otp|двофакторн\w*|двухфакторн\w*|cvv|cvc|iban|swift|номер\s+картки|номер\s+карты|банківськ\w*\s+реквізит\w*|банковск\w*\s+реквизит\w*|bank\s+account|картк\w*\s+номер|карт\w*\s+номер)\b",
        Opt);

    private static readonly Regex SecretValue = new(
        @"(?i)(?:\b(?:password|passwd|pwd|пароль|pin|пін|token|токен|api[_-]?key|secret|passphrase)\b\s*[:=]\s*\S{3,}|\b\d{4}\s*[- ]?\s*\d{4}\s*[- ]?\s*\d{4}\s*[- ]?\s*\d{4}\b|\b(?:otp|2fa|код|code)\b\s*[:=]?\s*\d{4,8}\b)",
        Opt);

    private static readonly Regex PrivateKeyPem = new(
        @"(?i)-----BEGIN [A-Z ]*PRIVATE KEY-----", Opt);

    // ---------- службові/негативні фільтри ----------
    private static readonly Regex Refusal = new(
        @"(?i)\b(не\s+запам['’]?ятовуй|не\s+запам['’]?ятай|не\s+запам['’]?ятовувати|не\s+записуй\s+у\s+пам['’]?ять|не\s+зберігай\s+у\s+пам['’]?ять|забудь\s+(це|про\s+це)|не\s+запоминай|не\s+запомни|не\s+сохраняй\s+в\s+память|не\s+надо\s+запоминать|забудь\s+(это|об\s+этом)|don['’]?t\s+(remember|memorize|save|store)|do\s+not\s+(remember|memorize|save|store)|forget\s+(this|that|it))\b",
        Opt);

    private static readonly Regex GreetingOrThanks = new(
        @"(?i)^\s*(привіт|вітаю|добрий\s+день|доброго\s+дня|доброго\s+ранку|доброї\s+ночі|доброе\s+утро|добрый\s+день|добрый\s+вечер|привет|здравствуй(те)?|hello|hi|hey|good\s+(morning|afternoon|evening|day)|дякую|дякуємо|спасибі|спасибо|благодарю|thanks|thank\s+you|thx|продовжуємо|продолжаем|continue|go\s+on|далі|дальше|ок|окей|добре|хорошо|ok|okay|так|да|yes|ні|нет|no|бувай|до\s+побачення|пока|bye|goodbye)\b[\s!,.\-–—]*(?:\S+[\s!,.\-–—]*){0,3}$",
        Opt);

    private static readonly Regex QuestionStart = new(
        @"(?i)^\s*(що|шо|як|чому|де|коли|хто|який|яка|яке|які|чи|хіба|скільки|что|как|почему|зачем|где|когда|кто|какой|какая|какое|какие|ли|сколько|what|how|why|where|when|who|which|whom|whose|do|does|did|can|could|is|are|was|were|will|would|should|have|has)\b",
        Opt);

    private static readonly Regex RequestStart = new(
        @"(?i)^\s*(поясни|поясніть|розкажи|розкажіть|скажи|скажіть|наведи|наведіть|допоможи|допоможіть|покажи|покажіть|переклади|переклад|explain|tell\s+me|show\s+me|describe|translate|объясни|расскажи|помоги|покажи|переведи)\b",
        Opt);

    private static readonly Regex OutputMarkers = new(
        @"(?i)(```|(?:^|\n)\s*(?:ось\s+результат|результат\s+виконання|вивід\s+команди|output\s*:|stdout\s*:|stderr\s*:|exit\s+code|process\s+exited|ps\s+[a-z]:\\|c:\\>|\$ |>>>\s)|результат\s+виконання\s+команди|command\s+output|traceback\s+\(most\s+recent|exception\s+in\s+thread)",
        Opt);

    private static readonly Regex QuotedText = new(
        @"^\s*(?:[>»“""]|«|цитата\s*[:—-]|quote\s*[:—-])|(?:сказав|сказала|написав|написала|говорить|говорит|пишет|said|says|wrote|writes)\s*[:,]?\s*[""«“]",
        Opt);

    private static readonly Regex ThirdParty = new(
        @"(?i)\b(?:мій|моя|моє|мої|мой|моя|моё|мои|моего|моей|мого|моєї|моєму|наш|наша|наше|наші|нашого|нашої|our|my)\s+(?:друг|подруга|друзі|брат|сестра|мати|мама|батько|тато|батьки|колега|колеги|сусід|сусідка|знайомий|знайома|родич|родичка|син|дочка|дружина|чоловік|хлопець|дівчина|шеф|начальник|друга|брата|сестры|сестру|коллеги|коллегу|соседа|друга|friend|friends|brother|sister|mother|father|mom|dad|parents|colleague|coworker|neighbor|neighbour|relative|son|daughter|wife|husband|boss|manager)\b|\b(?:він|вона|вони|he|she|they|он|она|они)\s+(?:сказав|сказала|написав|написала|говорить|говорит|said|says|wrote|writes|uses|use|використовує|использует|має|имеет|has)\b",
        Opt);

    private static readonly Regex Speculative = new(
        @"(?i)\b(можливо|мабуть|напевно|здається|якби|якщо\s+б|припустимо|наверное|возможно|кажется|если\s+бы|maybe|perhaps|probably|i\s+think|i\s+guess|suppose|if\s+i)\b",
        Opt);

    private static readonly Regex TemporaryTime = new(
        @"(?i)\b(вчора|щойно|тільки\s+що|вчера|только\s+что|yesterday|just\s+now|a\s+moment\s+ago)\b",
        Opt);

    // ---------- маркери виявлення ----------
    private static readonly Regex RememberPrefix = new(
        @"(?i)^\s*(?:будь\s+ласка[,\s]+)?(?:запам['’]?ятай(?:те)?|запомни(?:те)?|remember|please\s+remember)\b\s*[:,]?\s*(?:(?:що|что|that)\b\s*)?",
        Opt);

    private static readonly Regex LangMention = new(
        @"(?i)(українськ\w*|украинск\w*|англійськ\w*|английск\w*|російськ\w*|русск\w*|по-українськи|по-русски|українською|украинский|русский|английский|english|ukrainian|russian|укр\b|рос\b|англ\b)",
        Opt);

    private static readonly Regex LangPreference = new(
        @"(?i)\b(відповідай|відповідати|говори|говорити|спілкуйся|спілкуватися|пиши|писати|віддаю\s+перевагу|віддавати\s+перевагу|предпочитаю|отвечай|отвечать|общайся|общаться|писать|answer|reply|respond|speak|talk|communicate|write|prefer|отвечай|отвечать)\b",
        Opt);

    private static readonly Regex WorkflowStrong = new(
        @"(?i)(\bзавжди\s+(?:використовуй|використовувати|формуй|формувати|пиши|писати|роби|робити|відповідай|відповідати|давай|давати|показуй|показувати|форматуй|форматувати|зберігай|зберігати|надсилай|надсилати|повертай|повертати|додавай|додавати|тримай|тримати|говори|говорити|спілкуйся|спілкуватися)\b|\bніколи\s+не\s+(?:використовуй|використовувати|роби|робити|пиши|писати|форматуй|форматувати|відповідай|відповідати|говори|говорити)\b|\bвсегда\s+(?:используй|использовать|пиши|писать|делай|делать|форматируй|форматировать|отвечай|отвечать|возвращай|давай|говори|общайся)\b|\bникогда\s+не\s+(?:используй|использовать|пиши|писать|делай|делать|отвечай|отвечать|говори)\b|\b(?:always|never)\s+(?:use|format|write|answer|reply|return|put|give|do|keep|send|speak)\b|\bдля\s+мене\b.{0,40}\b(?:завжди|ніколи)\b|\bдля\s+меня\b.{0,40}\b(?:всегда|никогда)\b|\b(?:завжди|ніколи)\b.{0,40}\bдля\s+мене\b)",
        Opt);

    private static readonly Regex WorkflowFormat = new(
        @"(?i)(?:(?:команд\w*|command\w*|powershell|bash|shell|скрипт\w*|script\w*|код\w*|code\w*).{0,60}(?:одним\s+рядком|в\s+один\s+рядок|в\s+одну\s+строку|одной\s+строкой|one[\s-]?line|single[\s-]?line)|(?:одним\s+рядком|в\s+один\s+рядок|в\s+одну\s+строку|одной\s+строкой|one[\s-]?line|single[\s-]?line).{0,60}(?:команд\w*|command\w*|powershell|bash|shell|скрипт\w*|script\w*|код\w*|code\w*))",
        Opt);

    private static readonly Regex ConstraintMarker = new(
        @"(?i)(\bповинн\w*\b|\bповинен\b|\bповинна\b|\bмає\s+(?:працювати|бути|використовуватися|відповідати|підтримувати|містити|зберігатися|залишатися)\b|\bмають\s+(?:працювати|бути|відповідати|підтримувати|містити)\b|\bтільки\s+(?:на|через|в|у|з|для)\b|\bлише\s+(?:на|через|в|у|з|для)\b|\bне\s+можна\b|\bзаборонено\b|\bобмежен\w*\b|\bmust\b|\bshould\s+always\b|\bonly\s+(?:on|through|via|in|with|use|run|work)\b|\bcannot\b|\bnot\s+allowed\b|\bдолжн\w*\b|\bдолжен\b|\bдолжны\b|\bтолько\s+(?:на|через|в|у|с|для)\b|\bнельзя\b|\bзапрещено\b|\bобязательн\w*\b)",
        Opt);

    private static readonly Regex HardwareSpec = new(
        @"(?i)(\bпроцесор\w*\b|\bпроцессор\w*\b|\bcpu\b|\bathlon\b|\bryzen\b|\bintel\b|\bcore\s*i\d\b|\bpentium\b|\bceleron\b|\bвідеокарт\w*\b|\bвидеокарт\w*\b|\bgpu\b|\bnvidia\b|\bgeforce\b|\bradeon\b|\bоперативн\w*\s+пам['’]?ят\w*\b|\bоперативн\w*\s+памят\w*\b|\bозу\b|\bram\b|\bssd\b|\bhdd\b|\bnvme\b|\bматеринськ\w*\b|\bматеринск\w*\b|\bmotherboard\b|\bмонітор\w*\b|\bмонитор\w*\b|\bmonitor\b|\b\d+\s*(?:гб|gb|мб|mb|тб|tb)\s*(?:ram|озу|оперативн\w*|пам['’]?ят\w*|памят\w*|ssd|hdd|nvme)?\b)",
        Opt);

    private static readonly Regex HardwareDetail = new(
        @"(?i)(\bathlon\b|\bryzen\b|\bintel\b|\bcore\s*i\d\b|\bnvidia\b|\bgeforce\b|\bradeon\b|\b\d+\s*(?:гб|gb|мб|mb|тб|tb)\b)",
        Opt);

    private static readonly Regex FirstPerson = new(
        @"(?i)(\bя\b|\bмене\b|\bмені\b|\bмій\b|\bмоя\b|\bмоє\b|\bмої\b|\bмоєму\b|\bмоїй\b|\bмоїм\b|\bмоїх\b|\bмоєї\b|\bу\s+мене\b|\bmy\b|\bi\b|\bмой\b|\bмоя\b|\bмоё\b|\bмои\b|\bмоём\b|\bмоей\b|\bу\s+меня\b)",
        Opt);

    private static readonly Regex ProjectMarker = new(
        @"(?i)(\bя\s+(?:розробляю|розроблюю|створюю|будую|пишу|веду|підтримую|працюю\s+над)\b|\bрозробляю\b|\bстворюю\b|\bпрацюю\s+над\b|\bмій\s+(?:проєкт|проект|застосунок|додаток|сервіс|бот|сайт)\b|\bмоя\s+(?:програма|система|бібліотека)\b|\bmy\s+(?:project|app|application|service|bot|site|website|system|library)\b|\bi(?:'m|\s+am)?\s+(?:developing|building|creating|working\s+on)\b|\bi\s+(?:develop|build|create|work\s+on|maintain)\b|\bя\s+работаю\s+над\b|\bразрабатываю\b|\bсоздаю\b|\bмой\s+(?:проект|сервис|бот|сайт|приложение)\b|\bмоя\s+(?:программа|система|библиотека)\b|\bпроєкт\b|\bпроект\b)",
        Opt);

    private static readonly Regex DecisionMarker = new(
        @"(?i)(\bя\s+(?:вирішив|вирішила|обрав|обрала|вибрав|вибрала|відмовився|відмовилася|перейшов|перейшла)\b|\bми\s+вирішили\b|\bвирішено\b|\bвідтепер\b|\bтепер\s+я\s+буду\b|\bi\s+(?:decided|chose|have\s+decided|will\s+use|am\s+switching)\b|\bi've\s+decided\b|\bfrom\s+now\s+on\b|\bdecision\s*:|\bя\s+(?:решил|решила|выбрал|выбрала)\b|\bмы\s+решили\b|\bрешено\b|\bотныне\b|\bтеперь\s+я\s+буду\b)",
        Opt);

    private static readonly Regex GoalMarker = new(
        @"(?i)(\bя\s+хочу\s+(?:навчитися|вивчити|вивчитися|створити|побудувати|стати|переїхати|запустити|розвинути|зробити|досягти|отримати|купити|почати|завершити|реалізувати)\b|\bмоя\s+(?:мета|ціль)\b|\bпланую\s+(?:створити|зробити|вивчити|побудувати|запустити|переїхати|стати)\b|\bмаю\s+намір\b|\bпрагну\b|\bi\s+want\s+to\s+(?:learn|study|build|create|become|start|make|get|achieve|move|finish|master)\b|\bmy\s+goal\b|\bi\s+plan\s+to\b|\bi(?:'m|\s+am)\s+going\s+to\b|\bя\s+хочу\s+(?:научиться|выучить|создать|построить|стать|переехать|запустить|сделать|достичь|купить|начать|закончить)\b|\bмоя\s+цель\b|\bпланирую\b|\bнамерен\b|\bстремлюсь\b)",
        Opt);

    private static readonly Regex SkillMarker = new(
        @"(?i)(\bя\s+(?:вмію|знаю|володію|вивчаю|опанував|опанувала|програмую|розробляю\s+на)\b|\bмаю\s+досвід\b|\bз\s+досвідом\b|\bдосвід\s+(?:роботи|розробки|у|в|з)\b|\bя\s+працюю\s+(?:з|на|в|у)\b.{0,60}\b(?:років|роки|рік|досвід|c#|c\+\+|\.net|python|java|javascript|typescript|php|go|rust|sql|1с)\b|\bя\s+(?:програміст|розробник|інженер|дизайнер)\b|\bi\s+(?:know|can\s+(?:write|code|build|speak|program))\b|\bi\s+have\s+(?:\d+\s+years?\s+of\s+)?experience\b|\bi(?:'m|\s+am)\s+(?:a\s+)?[\w.#+ -]{0,30}\b(?:developer|programmer|engineer|designer)\b|\bi(?:'ve|\s+have)\s+been\s+(?:working|programming|coding)\b|\bя\s+(?:умею|знаю|владею|изучаю)\b|\bимею\s+опыт\b|\bя\s+(?:программист|разработчик|инженер|дизайнер)\b|\bя\s+работаю\s+(?:с|на|в)\b.{0,60}\b(?:лет|года|год|опыт)\b)",
        Opt);

    private static readonly Regex ProfileMarker = new(
        @"(?i)(\bмене\s+(?:звати|зовуть)\b|\bмені\s+\d+\s*(?:років|роки|рік)\b|\bя\s+(?:живу|проживаю|народився|народилася)\b|\bя\s+з\s+(?:міста|села|країни|києва|львова|харкова|одеси|дніпра|вінниці|полтави)\b|\bмоя\s+професія\b|\bя\s+працюю\s+(?:вчителем|вчителькою|лікарем|лікаркою|інженером|програмістом|розробником|дизайнером|менеджером|студентом|студенткою|викладачем|водієм|бухгалтером|юристом|економістом|підприємцем|фрілансером|робітником|майстром|аналітиком|тестувальником)\b|\bя\s+працюю\b|\bmy\s+name\s+is\b|\bi(?:'m|\s+am)\s+\d+\s+years?\s+old\b|\bi\s+(?:live|am\s+from|come\s+from)\b|\bi\s+work\s+as\b|\bi(?:'m|\s+am)\s+(?:a\s+)?(?:teacher|doctor|engineer|programmer|developer|designer|student|manager|driver|accountant|lawyer|freelancer|analyst|tester)\b|\bменя\s+зовут\b|\bмне\s+\d+\s*(?:лет|года|год)\b|\bя\s+(?:живу|из)\b|\bя\s+работаю\s+(?:учителем|врачом|инженером|программистом|разработчиком|дизайнером|менеджером|студентом|преподавателем|водителем|бухгалтером|юристом|фрилансером|аналитиком|тестировщиком)\b|\bя\s+работаю\b|\bмоя\s+профессия\b)",
        Opt);

    private static readonly Regex SoftwareKeyword = new(
        @"(?i)(\bwindows(?:\s+\d+)?\b|\blinux\b|\bubuntu\b|\bdebian\b|\bfedora\b|\barch\s+linux\b|\bmacos\b|\bmac\s+os\b|\bdotnet\b|\.net\b|\bpython\b|\bnode\.?js\b|\bjava\b|\bdocker\b|\bkubernetes\b|\bpostgres(?:ql)?\b|\bsqlite\b|\bmysql\b|\bvscode\b|\bvs\s+code\b|\bvisual\s+studio\b|\bgit\b|\bchrome\b|\bfirefox\b|\bblender\b|\bphotoshop\b|\bfigma\b|\blibreoffice\b|\bmicrosoft\s+office\b|\bвстановлен\w*\b|\bустановлен\w*\b|\bопераційна\s+система\b|\bоперационная\s+система\b|\bбраузер\w*\b|\bредактор\w*\s+коду\b|\bide\b)",
        Opt);

    private static readonly Regex SoftwareStrong = new(
        @"(?i)(\bвстановлен\w*\b|\bустановлен\w*\b|\binstalled\b|\bя\s+використовую\b|\bя\s+користуюсь\b|\bi\s+use\b|\bi\s+am\s+using\b|\bi'm\s+using\b|\bя\s+использую\b)",
        Opt);

    private static readonly Regex InterestMarker = new(
        @"(?i)(\bцікавлюся\b|\bцікавлюсь\b|\bзахоплююся\b|\bзахоплюсь\b|\bмене\s+цікавить\b|\bмоє\s+хобі\b|\bi(?:'m|\s+am)\s+interested\s+in\b|\bi(?:'m|\s+am)\s+into\b|\bmy\s+hobby\b|\bинтересуюсь\b|\bувлекаюсь\b|\bменя\s+интересует\b|\bмоё\s+хобби\b)",
        Opt);

    private static readonly Regex PreferenceMarker = new(
        @"(?i)(\bя\s+віддаю\s+перевагу\b|\bя\s+надаю\s+перевагу\b|\bвіддаю\s+перевагу\b|\bмені\s+подобається\b|\bмені\s+подобаються\b|\bмені\s+зручніше\b|\bмені\s+краще\b|\bмені\s+більше\s+до\s+вподоби\b|\bя\s+люблю\b|\bя\s+обожнюю\b|\bя\s+волію\b|\bя\s+хочу,?\s+щоб\b|\bi\s+prefer\b|\bi\s+like\b|\bi\s+love\b|\bi\s+enjoy\b|\bi(?:'d|\s+would)\s+rather\b|\bi(?:'m|\s+am)\s+fond\s+of\b|\bi\s+want\b.{1,60}\bto\b|\bя\s+предпочитаю\b|\bмне\s+нравится\b|\bмне\s+нравятся\b|\bя\s+люблю\b|\bя\s+обожаю\b|\bмне\s+удобнее\b|\bя\s+хочу,?\s+чтобы\b)",
        Opt);

    private static readonly Regex InterestKeyword = new(
        @"(?i)(астрономі\w*|астрономи\w*|музик\w*|музык\w*|футбол\w*|спорт\w*|історі\w*|истори\w*|наук\w*|кіно\b|кино\b|фільм\w*|фильм\w*|книг\w*|читанн\w*|чтени\w*|подорож\w*|путешеств\w*|фотограф\w*|мистецтв\w*|искусств\w*|кулінар\w*|кулинар\w*|програмуванн\w*|программирован\w*|математик\w*|фізик\w*|физик\w*|хімі\w*|хими\w*|біолог\w*|биолог\w*|психолог\w*|філософ\w*|философ\w*|дизайн\w*|шах\w*|шахмат\w*|ігор\b|игр\b|риболов\w*|садівниц\w*|садоводств\w*|автомобіл\w*|автомобил\w*|astronom\w*|music\w*|football\w*|soccer\w*|sport\w*|history\w*|science\w*|cinema\w*|movie\w*|book\w*|reading\w*|travel\w*|photograph\w*|art\w*|cooking\w*|programming\w*|math\w*|physic\w*|chemistry\w*|biology\w*|psychology\w*|philosophy\w*|design\w*|chess\w*|game\w*|fishing\w*|garden\w*|car\w*)",
        Opt);

    private static readonly Regex SentenceSplit = new(@"(?<=[.!?])\s+|\r?\n+", RegexOptions.Compiled);
    private static readonly Regex TokenSplit = new(@"[^\p{L}\p{N}#+.'’\-]+", RegexOptions.Compiled);

    // ==================== public API ====================

    public static DetectionResult Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new DetectionResult { SkipReason = "empty" };

        var raw = text.Trim();
        if (raw.Length > MaxAnalyzeChars) raw = raw[..MaxAnalyzeChars];
        var lang = DetectLanguage(raw);

        // 1. Конфіденційність — до будь-якого аналізу й до створення пропозиції.
        var privacy = CheckPrivacy(raw);
        if (privacy is not null)
            return new DetectionResult { PrivacyBlocked = true, PrivacyReason = privacy, Language = lang };

        // 2. Негативні фільтри рівня повідомлення.
        var skip = CheckMessageSkip(raw);
        if (skip is not null)
            return new DetectionResult { SkipReason = skip, Language = lang };

        // 3. Речення.
        var facts = new List<DetectedFact>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sentences = SentenceSplit.Split(raw);
        foreach (var sentenceRaw in sentences)
        {
            if (facts.Count >= MaxFactsPerMessage) break;
            var sentence = sentenceRaw.Trim();
            if (sentence.Length < 8) continue;
            if (sentence.EndsWith('?')) continue;
            if (CheckSentenceSkip(sentence) is not null) continue;

            var fact = DetectInSentence(sentence, lang);
            if (fact is null) continue;
            if (!seen.Add(fact.Content)) continue;
            facts.Add(fact);
        }

        return new DetectionResult
        {
            Facts = facts,
            Language = lang,
            SkipReason = facts.Count == 0 ? "no_fact" : null
        };
    }

    // ==================== privacy / negative filters ====================

    /// <summary>Перевірка конфіденційності тексту (без розкриття секрету): причина блокування або null.</summary>
    public static string? PrivacyReason(string? text) => string.IsNullOrEmpty(text) ? null : CheckPrivacy(text);

    private static string? CheckPrivacy(string text)
    {
        if (PrivateKeyPem.IsMatch(text)) return "private_key";
        if (Redactor.Redact(text) != text) return "secret_pattern";
        if (SecretValue.IsMatch(text)) return "secret_value";
        if (SecretKeyword.IsMatch(text)) return "secret_keyword";
        return null;
    }

    private static string? CheckMessageSkip(string text)
    {
        if (Refusal.IsMatch(text)) return "refusal";
        if (GreetingOrThanks.IsMatch(text)) return "smalltalk";
        if (OutputMarkers.IsMatch(text)) return "command_output";
        if (QuotedText.IsMatch(text)) return "quoted_text";
        if (ThirdParty.IsMatch(text)) return "third_party";
        if (Speculative.IsMatch(text)) return "speculative";
        if (TemporaryTime.IsMatch(text)) return "temporary";
        var trimmed = text.Trim();
        if (trimmed.EndsWith('?')) return "question";
        if (QuestionStart.IsMatch(trimmed)) return "question";
        if (RequestStart.IsMatch(trimmed)) return "request";
        return null;
    }

    private static string? CheckSentenceSkip(string sentence)
    {
        if (Refusal.IsMatch(sentence)) return "refusal";
        if (OutputMarkers.IsMatch(sentence)) return "command_output";
        if (QuotedText.IsMatch(sentence)) return "quoted_text";
        if (ThirdParty.IsMatch(sentence)) return "third_party";
        if (Speculative.IsMatch(sentence)) return "speculative";
        if (TemporaryTime.IsMatch(sentence)) return "temporary";
        if (QuestionStart.IsMatch(sentence)) return "question";
        return null;
    }

    // ==================== rules ====================

    private sealed record RuleHit(string Category, string? Canonical, string Reason, double Score);

    private static DetectedFact? DetectInSentence(string sentence, string lang)
    {
        var work = sentence.Trim();
        var remember = false;
        var rm = RememberPrefix.Match(work);
        if (rm.Success)
        {
            remember = true;
            work = work[rm.Length..].Trim();
        }
        if (work.Length < 6) return null;

        RuleHit? hit = null;
        if (TryLanguage(work, lang) is { } langHit) hit = langHit;
        else if (WorkflowStrong.IsMatch(work) || WorkflowFormat.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Workflow, null, "workflow_marker", WorkflowStrong.IsMatch(work) ? 0.86 : 0.72);
        else if (ConstraintMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Constraint, null, "constraint_marker", 0.84);
        else if (HardwareSpec.IsMatch(work) && FirstPerson.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Hardware, null, "hardware_spec", HardwareDetail.IsMatch(work) ? 0.88 : 0.72);
        else if (ProjectMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Project, null, "project_marker", 0.84);
        else if (DecisionMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Decision, null, "decision_marker", 0.86);
        else if (GoalMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Goal, null, "goal_marker", 0.76);
        else if (SkillMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Skill, null, "skill_marker", 0.74);
        else if (ProfileMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Profile, null, "profile_marker", 0.82);
        else if (SoftwareKeyword.IsMatch(work) && FirstPerson.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Software, null, "software_keyword", SoftwareStrong.IsMatch(work) ? 0.82 : 0.72);
        else if (InterestMarker.IsMatch(work)) hit = new RuleHit(MemorySuggestionCategories.Interest, null, "interest_marker", 0.72);
        else if (PreferenceMarker.IsMatch(work))
            hit = InterestKeyword.IsMatch(work)
                ? new RuleHit(MemorySuggestionCategories.Interest, null, "interest_keyword", 0.72)
                : new RuleHit(MemorySuggestionCategories.Preference, null, "preference_marker", 0.7);

        if (hit is null) return null;

        // Remember-маркер підвищує впевненість, але не затверджує факт.
        var score = hit.Score;
        if (remember) score = Math.Min(0.95, Math.Max(score, 0.9) + 0.02);
        if (hit.Category == MemorySuggestionCategories.Profile && ProfileMarker.IsMatch(work) && !Regex.IsMatch(work, @"(?i)(звати|зовуть|name\s+is|\d+\s*(років|лет|years?\s+old)|живу|live|працюю|work|професі|профес)"))
            score = Math.Min(score, 0.68);
        score = Math.Round(score, 3);
        var confidence = score >= 0.8 ? MemoryConfidenceLevels.High : score >= 0.55 ? MemoryConfidenceLevels.Medium : MemoryConfidenceLevels.Low;

        var content = hit.Canonical ?? NormalizeStatement(work, lang);
        content = CleanContent(content);
        if (content.Length == 0) return null;
        if (Redactor.Redact(content) != content) return null;
        if (SecretKeyword.IsMatch(content) || SecretValue.IsMatch(content)) return null;

        // Занадто загальний/короткий зміст — LOW (не створюється, див. політику в документації).
        var tokens = TokenSplit.Split(content).Where(t => t.Length > 0).ToList();
        var letterTokens = tokens.Count(t => t.Any(char.IsLetter) && t.Length >= 3);
        if (content.Length < 12 || tokens.Count < 3 || letterTokens < 2) score = Math.Min(score, 0.4);
        if (IsVagueEnding(content)) score = Math.Min(score, 0.45);

        confidence = score >= 0.8 ? MemoryConfidenceLevels.High : score >= 0.55 ? MemoryConfidenceLevels.Medium : MemoryConfidenceLevels.Low;
        return new DetectedFact
        {
            Content = content,
            Category = hit.Category,
            Confidence = confidence,
            Score = score,
            Reason = remember ? "remember_" + hit.Reason : hit.Reason,
            SourceSentence = sentence,
            Language = lang
        };
    }

    private static RuleHit? TryLanguage(string work, string lang)
    {
        if (!LangMention.IsMatch(work) || !LangPreference.IsMatch(work)) return null;
        var l = work.ToLowerInvariant();
        string target;
        if (Regex.IsMatch(l, "українськ|украинск|по-українськи|українською|ukrainian")) target = "uk";
        else if (Regex.IsMatch(l, "російськ|русск|по-русски|russian")) target = "ru";
        else if (Regex.IsMatch(l, "англійськ|английск|english")) target = "en";
        else return null;

        var strong = Regex.IsMatch(l, @"завжди|всегда|always|перевагу|предпочитаю|prefer|постійно|надалі");
        var canonical = lang switch
        {
            ChatLanguages.Russian => target switch
            {
                "uk" => "Пользователь предпочитает ответы на украинском языке",
                "ru" => "Пользователь предпочитает ответы на русском языке",
                _ => "Пользователь предпочитает ответы на английском языке"
            },
            ChatLanguages.English => target switch
            {
                "uk" => "User prefers replies in Ukrainian",
                "ru" => "User prefers replies in Russian",
                _ => "User prefers replies in English"
            },
            _ => target switch
            {
                "ru" => "Користувач віддає перевагу відповідям російською мовою",
                "en" => "Користувач віддає перевагу відповідям англійською мовою",
                _ => "Користувач віддає перевагу відповідям українською мовою"
            }
        };
        return new RuleHit(MemorySuggestionCategories.Language, canonical, "language_preference", strong ? 0.88 : 0.68);
    }

    private static bool IsVagueEnding(string content)
    {
        var c = content.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return Regex.IsMatch(c, @"(?i)\b(це|це\s+все|це\s+щось|щось|щось\s+таке|that|this|it|something|это|это\s+всё|что-то)\s*$");
    }

    private static string CleanContent(string content)
    {
        var s = Regex.Replace(content.Trim(), @"\s+", " ");
        s = s.TrimEnd('.', '!', ';', ':', ' ');
        if (s.Length > MaxContentChars) s = s[..(MaxContentChars - 1)].TrimEnd() + "…";
        return s;
    }

    // ==================== language / normalization ====================

    public static string DetectLanguage(string text)
    {
        var hasCyrillic = text.Any(c => c >= '\u0400' && c <= '\u04FF');
        if (!hasCyrillic) return ChatLanguages.English;
        var lower = text.ToLowerInvariant();
        var uk = lower.Count(c => c is 'і' or 'ї' or 'є' or 'ґ' or 'І' or 'Ї' or 'Є' or 'Ґ');
        var ru = lower.Count(c => c is 'ы' or 'э' or 'ъ' or 'ё');
        if (uk > 0) return ChatLanguages.Ukrainian;
        if (ru > 0) return ChatLanguages.Russian;
        // Без унікальних літер: евристика за типовими словами (uk/ru).
        var ruHits = Regex.Matches(lower, @"\b(что|как|это|или|для|меня|есть|очень|только|уже|тоже|мой|моё|мои|компьютер|использую|предпочитаю|учусь|привет|отвечай|всегда|никогда|русски|проект|работаю|хочет|использует|пользуюсь|создаю|планирую)\b").Count;
        var ukHits = Regex.Matches(lower, @"\b(мій|моє|мої|комп['’]?ютер|використовую|віддаю|навчаюся|привіт|відповідай|завжди|ніколи|українськ|проєкт|працюю|хоче|використовує|подобається|цікавлюся|вмію|мені|мене|тобі|створюю|планую)\b").Count;
        if (ruHits > ukHits) return ChatLanguages.Russian;
        return ChatLanguages.Ukrainian;
    }

    public static string NormalizeStatement(string sentence, string lang)
    {
        var s = Regex.Replace((sentence ?? "").Trim(), @"\s+", " ");
        s = s.TrimEnd('.', '!', ';', ':', ' ');
        if (lang == ChatLanguages.English) return NormalizeEn(s);
        if (lang == ChatLanguages.Russian) return NormalizeRu(s);
        return NormalizeUk(s);
    }

    private static readonly Dictionary<string, string> ThirdUk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["люблю"] = "любить", ["роблю"] = "робить", ["хочу"] = "хоче", ["можу"] = "може", ["пишу"] = "пише",
        ["ходжу"] = "ходить", ["їм"] = "їсть", ["п'ю"] = "п'є", ["бачу"] = "бачить", ["маю"] = "має",
        ["знаю"] = "знає", ["вмію"] = "вміє", ["вивчаю"] = "вивчає", ["використовую"] = "використовує",
        ["працюю"] = "працює", ["розробляю"] = "розробляє", ["створюю"] = "створює", ["будую"] = "будує",
        ["планую"] = "планує", ["віддаю"] = "віддає", ["надаю"] = "надає", ["цікавлюся"] = "цікавиться",
        ["цікавлюсь"] = "цікавиться", ["захоплююся"] = "захоплюється", ["захоплюсь"] = "захоплюється",
        ["займаюсь"] = "займається", ["займаюся"] = "займається", ["користуюся"] = "користується",
        ["користуюсь"] = "користується", ["вважаю"] = "вважає", ["живу"] = "живе", ["проживаю"] = "проживає",
        ["народився"] = "народився", ["народилася"] = "народилася", ["прагну"] = "прагне", ["сподіваюся"] = "сподівається",
        ["сподіваюсь"] = "сподівається", ["навчаюся"] = "навчається", ["навчаюсь"] = "навчається", ["граю"] = "грає",
        ["читаю"] = "читає", ["слухаю"] = "слухає", ["дивлюся"] = "дивиться", ["дивлюсь"] = "дивиться",
        ["подорожую"] = "подорожує", ["фотографую"] = "фотографує", ["готую"] = "готує", ["колекціоную"] = "колекціонує",
        ["володію"] = "володіє", ["розумію"] = "розуміє", ["пам'ятаю"] = "пам'ятає", ["забуваю"] = "забуває",
        ["потребую"] = "потребує", ["збираюся"] = "збирається", ["збираюсь"] = "збирається", ["вирішив"] = "вирішив",
        ["вирішила"] = "вирішила", ["обрав"] = "обрав", ["обрала"] = "обрала", ["вибрав"] = "вибрав", ["вибрала"] = "вибрала",
        ["відмовився"] = "відмовився", ["відмовилася"] = "відмовилася", ["перейшов"] = "перейшов", ["перейшла"] = "перейшла",
        ["опанував"] = "опанував", ["опанувала"] = "опанувала", ["програмую"] = "програмує"
    };

    private static readonly Dictionary<string, string> ThirdRu = new(StringComparer.OrdinalIgnoreCase)
    {
        ["люблю"] = "любит", ["хочу"] = "хочет", ["могу"] = "может", ["пишу"] = "пишет", ["знаю"] = "знает",
        ["умею"] = "умеет", ["владею"] = "владеет", ["использую"] = "использует", ["работаю"] = "работает",
        ["разрабатываю"] = "разрабатывает", ["создаю"] = "создаёт", ["планирую"] = "планирует",
        ["предпочитаю"] = "предпочитает", ["интересуюсь"] = "интересуется", ["увлекаюсь"] = "увлекается",
        ["занимаюсь"] = "занимается", ["пользуюсь"] = "пользуется", ["живу"] = "живёт", ["учусь"] = "учится",
        ["изучаю"] = "изучает", ["решил"] = "решил", ["решила"] = "решила", ["выбрал"] = "выбрал", ["выбрала"] = "выбрала",
        ["отдаю"] = "отдаёт", ["считаю"] = "считает", ["играю"] = "играет", ["читаю"] = "читает", ["слушаю"] = "слушает",
        ["смотрю"] = "смотрит", ["путешествую"] = "путешествует", ["фотографирую"] = "фотографирует", ["готовлю"] = "готовит",
        ["коллекционирую"] = "коллекционирует", ["понимаю"] = "понимает", ["помню"] = "помнит", ["стремлюсь"] = "стремится",
        ["собираюсь"] = "собирается", ["намерен"] = "намерен", ["отказался"] = "отказался", ["отказалась"] = "отказалась"
    };

    private static readonly Dictionary<string, string> ThirdEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["use"] = "uses", ["have"] = "has", ["do"] = "does", ["go"] = "goes", ["am"] = "is", ["is"] = "is",
        ["know"] = "knows", ["like"] = "likes", ["love"] = "loves", ["prefer"] = "prefers", ["want"] = "wants",
        ["work"] = "works", ["develop"] = "develops", ["build"] = "builds", ["create"] = "creates", ["live"] = "lives",
        ["study"] = "studies", ["learn"] = "learns", ["play"] = "plays", ["read"] = "reads", ["write"] = "writes",
        ["speak"] = "speaks", ["enjoy"] = "enjoys", ["need"] = "needs", ["own"] = "owns", ["run"] = "runs",
        ["make"] = "makes", ["get"] = "gets", ["think"] = "thinks", ["feel"] = "feels", ["drive"] = "drives",
        ["teach"] = "teaches", ["watch"] = "watches", ["listen"] = "listens", ["travel"] = "travels", ["cook"] = "cooks",
        ["draw"] = "draws", ["code"] = "codes", ["program"] = "programs", ["design"] = "designs", ["maintain"] = "maintains",
        ["support"] = "supports", ["manage"] = "manages", ["test"] = "tests", ["decided"] = "decided", ["chose"] = "chose",
        ["installed"] = "installed", ["switched"] = "switched", ["started"] = "started", ["moved"] = "moved",
        ["bought"] = "bought", ["built"] = "built", ["created"] = "created", ["learned"] = "learned", ["studied"] = "studied",
        ["worked"] = "worked", ["lived"] = "lived", ["used"] = "used", ["preferred"] = "preferred", ["liked"] = "liked",
        ["loved"] = "loved", ["wanted"] = "wanted", ["needed"] = "needed", ["made"] = "made", ["got"] = "got",
        ["wrote"] = "wrote", ["spoke"] = "spoke", ["drove"] = "drove", ["taught"] = "taught", ["watched"] = "watched",
        ["listened"] = "listened", ["traveled"] = "traveled", ["cooked"] = "cooked", ["drew"] = "drew", ["designed"] = "designed",
        ["maintained"] = "maintained", ["supported"] = "supported", ["managed"] = "managed", ["tested"] = "tested",
        ["ran"] = "ran", ["went"] = "went", ["saw"] = "saw", ["had"] = "had", ["was"] = "was", ["were"] = "were"
    };

    private static string NormalizeUk(string s)
    {
        s = Regex.Replace(s, @"(?i)\b(будь\s+ласка|прошу)\b[,\s]*", "");
        s = Regex.Replace(s, @"(?i)\bформуй\b", "формувати");
        s = Regex.Replace(s, @"(?i)\bвикористовуй\b", "використовувати");
        s = Regex.Replace(s, @"(?i)\bвідповідай\b", "відповідати");
        s = Regex.Replace(s, @"(?i)\bпиши\b", "писати");
        s = Regex.Replace(s, @"(?i)\bроби\b", "робити");
        s = Regex.Replace(s, @"(?i)\bформатуй\b", "форматувати");
        s = Regex.Replace(s, @"(?i)\bдавай\b", "давати");
        s = Regex.Replace(s, @"(?i)\bпоказуй\b", "показувати");
        s = Regex.Replace(s, @"(?i)\bнадсилай\b", "надсилати");
        s = Regex.Replace(s, @"(?i)\bповертай\b", "повертати");
        s = Regex.Replace(s, @"(?i)\bзберігай\b", "зберігати");
        s = Regex.Replace(s, @"(?i)\bтримай\b", "тримати");
        s = Regex.Replace(s, @"(?i)\bговори\b", "говорити");
        s = Regex.Replace(s, @"(?i)\bспілкуйся\b", "спілкуватися");
        s = Regex.Replace(s, @"(?i)\bмене\s+звати\b", "користувача звати");
        s = Regex.Replace(s, @"(?i)\bмені\s+подобаються\b", "користувачу подобаються");
        s = Regex.Replace(s, @"(?i)\bмені\s+подобається\b", "користувачу подобається");
        s = Regex.Replace(s, @"(?i)\bмені\s+зручніше\b", "користувачу зручніше");
        s = Regex.Replace(s, @"(?i)\bмені\s+краще\b", "користувачу краще");
        s = Regex.Replace(s, @"(?i)\bу\s+мене\s+є\b", "у користувача є");
        s = Regex.Replace(s, @"(?i)\bу\s+мене\b", "у користувача");
        s = Regex.Replace(s, @"(?i)\bдля\s+мене\b", "для користувача");
        s = Regex.Replace(s, @"(?i)\bзі\s+мною\b", "з користувачем");
        s = Regex.Replace(s, @"(?i)\bмене\b", "користувача");
        s = Regex.Replace(s, @"(?i)\bмені\b", "користувачу");
        s = Possessive(s, @"мій|моя|моє|мої|моєму|моїй|моїм|моїх|моєї|мою", "користувача",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "повинні", "повинен", "повинна", "має", "мають", "є", "може", "можуть", "буде", "будуть", "працює",
                "працюють", "використовує", "використовують", "встановлена", "встановлено", "любить", "люблю", "хоче",
                "хочу", "звати", "стоїть", "знаходиться", "тільки", "лише", "завжди", "ніколи", "дуже", "понад", "більше",
                "менше", "для", "на", "в", "у", "з", "і", "та", "але", "що", "який", "яка", "яке", "які", "це", "цей", "ця"
            });
        s = Regex.Replace(s, @"(?i)\bя\s+([\p{L}'’\-]+)", m => "користувач " + ToThird(m.Groups[1].Value, ThirdUk, "uk"));
        s = Regex.Replace(s, @"(?i)\bя\b", "користувач");
        return Capitalize(s);
    }

    private static string NormalizeRu(string s)
    {
        s = Regex.Replace(s, @"(?i)\b(пожалуйста|прошу)\b[,\s]*", "");
        s = Regex.Replace(s, @"(?i)\bиспользуй\b", "использовать");
        s = Regex.Replace(s, @"(?i)\bпиши\b", "писать");
        s = Regex.Replace(s, @"(?i)\bделай\b", "делать");
        s = Regex.Replace(s, @"(?i)\bотвечай\b", "отвечать");
        s = Regex.Replace(s, @"(?i)\bформатируй\b", "форматировать");
        s = Regex.Replace(s, @"(?i)\bвозвращай\b", "возвращать");
        s = Regex.Replace(s, @"(?i)\bдавай\b", "давать");
        s = Regex.Replace(s, @"(?i)\bпоказывай\b", "показывать");
        s = Regex.Replace(s, @"(?i)\bсохраняй\b", "сохранять");
        s = Regex.Replace(s, @"(?i)\bговори\b", "говорить");
        s = Regex.Replace(s, @"(?i)\bобщайся\b", "общаться");
        s = Regex.Replace(s, @"(?i)\bменя\s+зовут\b", "пользователя зовут");
        s = Regex.Replace(s, @"(?i)\bмне\s+нравятся\b", "пользователю нравятся");
        s = Regex.Replace(s, @"(?i)\bмне\s+нравится\b", "пользователю нравится");
        s = Regex.Replace(s, @"(?i)\bмне\s+удобнее\b", "пользователю удобнее");
        s = Regex.Replace(s, @"(?i)\bу\s+меня\s+есть\b", "у пользователя есть");
        s = Regex.Replace(s, @"(?i)\bу\s+меня\b", "у пользователя");
        s = Regex.Replace(s, @"(?i)\bдля\s+меня\b", "для пользователя");
        s = Regex.Replace(s, @"(?i)\bменя\b", "пользователя");
        s = Regex.Replace(s, @"(?i)\bмне\b", "пользователю");
        s = Possessive(s, @"мой|моя|моё|мои|моём|моей|моим|моих|мою", "пользователя",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "должны", "должен", "должна", "имеет", "имеют", "есть", "может", "могут", "будет", "будут", "работает",
                "работают", "использует", "используют", "установлена", "установлено", "любит", "люблю", "хочет", "хочу",
                "зовут", "стоит", "находится", "только", "лишь", "всегда", "никогда", "очень", "более", "больше", "меньше",
                "для", "на", "в", "у", "с", "и", "а", "но", "что", "который", "которая", "которое", "которые", "это", "этот", "эта"
            });
        s = Regex.Replace(s, @"(?i)\bя\s+([\p{L}'’\-]+)", m => "пользователь " + ToThird(m.Groups[1].Value, ThirdRu, "ru"));
        s = Regex.Replace(s, @"(?i)\bя\b", "пользователь");
        return Capitalize(s);
    }

    private static string NormalizeEn(string s)
    {
        s = Regex.Replace(s, @"(?i)\bplease\b[,\s]*", "");
        s = Regex.Replace(s, @"(?i)\bI'm\b", "I am");
        s = Regex.Replace(s, @"(?i)\bI've\b", "I have");
        s = Regex.Replace(s, @"(?i)\bI'd\b", "I would");
        s = Regex.Replace(s, @"(?i)\bmy\s+([\p{L}\p{N}'’\-]+)", m => "user's " + m.Groups[1].Value.ToLowerInvariant());
        s = Regex.Replace(s, @"(?i)\bfor\s+me\b", "for the user");
        s = Regex.Replace(s, @"(?i)\bme\b", "the user");
        s = Regex.Replace(s, @"(?i)\bI\s+am\b", "User is");
        s = Regex.Replace(s, @"(?i)\bI\s+have\b", "User has");
        s = Regex.Replace(s, @"(?i)\bI\s+((?:always|never|often|usually|also|really|sometimes|mostly)\s+)?([a-z]+)", m =>
        {
            var adv = m.Groups[1].Success ? m.Groups[1].Value : "";
            return "User " + adv + ToThird(m.Groups[2].Value, ThirdEn, "en");
        });
        s = Regex.Replace(s, @"(?i)\bI\b", "User");
        return Capitalize(s);
    }

    private static string Possessive(string s, string possessives, string suffix, HashSet<string> stop)
    {
        var rx = new Regex(@"(?i)\b(?:" + possessives + @")\s+((?:[\p{L}\p{N}'’\-]+)(?:\s+[\p{L}\p{N}'’\-]+){0,2})", RegexOptions.CultureInvariant);
        return rx.Replace(s, m =>
        {
            var words = m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var idx = 0;
            while (idx < words.Length && !stop.Contains(words[idx].Trim('.', ',', ';', ':', '!', '?'))) idx++;
            if (idx == 0) return m.Value;
            var noun = string.Join(" ", words.Take(idx));
            var tail = idx < words.Length ? " " + string.Join(" ", words.Skip(idx)) : "";
            return noun + " " + suffix + tail;
        });
    }

    private static string ToThird(string word, Dictionary<string, string> map, string lang)
    {
        if (map.TryGetValue(word, out var known)) return known;
        var w = word.ToLowerInvariant();
        if (map.TryGetValue(w, out known)) return PreserveCase(word, known);
        if (lang == "en")
        {
            if (w.EndsWith("ed") || w.EndsWith("s") || w.EndsWith("ing")) return word;
            if (w.EndsWith("y") && w.Length > 1 && !"aeiou".Contains(w[^2])) return w[..^1] + "ies";
            if (w.EndsWith("o") || w.EndsWith("ch") || w.EndsWith("sh") || w.EndsWith("x") || w.EndsWith("z") || w.EndsWith("s")) return w + "es";
            return w + "s";
        }
        if (w.EndsWith("ю"))
        {
            var stem = w[..^1];
            return stem + (lang == "ru" ? "ет" : "є");
        }
        if (w.EndsWith("у"))
        {
            var stem = w[..^1];
            return stem + (lang == "ru" ? "ет" : "е");
        }
        return word;
    }

    private static string PreserveCase(string original, string replacement) =>
        original.Length > 0 && char.IsUpper(original[0])
            ? char.ToUpperInvariant(replacement[0]) + replacement[1..]
            : replacement;

    private static string Capitalize(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return s;
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}
