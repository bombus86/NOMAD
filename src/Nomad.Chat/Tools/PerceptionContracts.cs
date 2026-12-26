using System.Text.Json.Nodes;
using Nomad.Core.Errors;

namespace Nomad.Chat.Tools;

// =====================================================================================
// ДОПОВНЕННЯ ADVANCED-01E — PERCEPTION, AUDIO, VIDEO & COMPUTER VISION READINESS
// Архітектурні контракти майбутніх модулів сприйняття. На етапі ADVANCED-01E жоден
// медіа-рушій не підключається: визначено лише типи даних, провайдери, каталог
// можливостей і точки розширення. Запланована можливість ніколи не вважається
// реалізованою чи доступною.
// =====================================================================================

/// <summary>Типи вхідних/вихідних даних інструментів (доповнення §7). Великі бінарні дані передаються лише через контрольовані посилання.</summary>
public static class ToolDataTypes
{
    public const string Text = "Text";
    public const string Json = "JSON";
    public const string StructuredData = "StructuredData";
    public const string FileReference = "FileReference";
    public const string AudioFile = "AudioFile";
    public const string AudioStream = "AudioStream";
    public const string Image = "Image";
    public const string ImageFrame = "ImageFrame";
    public const string VideoFile = "VideoFile";
    public const string VideoStream = "VideoStream";
    public const string DeviceReference = "DeviceReference";
    public const string ModelReference = "ModelReference";
    public const string DetectionResult = "DetectionResult";
    public const string PerceptionEvent = "PerceptionEvent";

    public static readonly string[] All =
    {
        Text, Json, StructuredData, FileReference, AudioFile, AudioStream, Image, ImageFrame, VideoFile,
        VideoStream, DeviceReference, ModelReference, DetectionResult, PerceptionEvent
    };

    public static bool IsKnown(string? type) => type is not null && All.Contains(type, StringComparer.Ordinal);
}

/// <summary>Режими виконання майбутніх інструментів (доповнення §8).</summary>
public static class ToolExecutionModes
{
    public const string OneShot = "ONESHOT";
    public const string Batch = "BATCH";
    public const string Streaming = "STREAMING";
    public const string LongRunningSession = "SESSION";
    public const string EventDriven = "EVENT_DRIVEN";

    public static readonly string[] All = { OneShot, Batch, Streaming, LongRunningSession, EventDriven };

    public static bool IsKnown(string? mode) => mode is not null && All.Contains(mode, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Чутливі ресурси й окремі дозволи (доповнення §13). Кожен ресурс — окремий дозвіл:
/// дозвіл на камеру не означає дозволу на збереження відео, дозвіл на мікрофон — на постійний запис,
/// дозвіл на виявлення облич — на встановлення особи.
/// </summary>
public static class ToolSensitiveResources
{
    public const string Microphone = "microphone";
    public const string Camera = "camera";
    public const string AudioRecording = "audio.record";
    public const string VideoRecording = "video.record";
    public const string PhotoCapture = "photo.capture";
    public const string FaceDetection = "face.detect";
    public const string FaceRecognition = "face.recognize";
    public const string AudioStorage = "audio.store";
    public const string VideoStorage = "video.store";
    public const string ExternalTransfer = "external.transfer";

    public static readonly string[] All =
    {
        Microphone, Camera, AudioRecording, VideoRecording, PhotoCapture, FaceDetection, FaceRecognition,
        AudioStorage, VideoStorage, ExternalTransfer
    };

    public static bool IsKnown(string? resource) =>
        resource is not null && All.Contains(resource.Trim().ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>Ім'я окремого дозволу для ресурсу (наприклад, microphone → microphone.access).</summary>
    public static string PermissionFor(string resource) =>
        resource == Microphone || resource == Camera ? resource + ".access" : resource;

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<string>? resources) =>
        (resources ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim().ToLowerInvariant())
            .Select(PermissionFor)
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

/// <summary>Ідентифікатори провайдерів інструментів. Вбудовані інструменти NOMAD мають провайдера "nomad.builtin".</summary>
public static class ToolProviders
{
    public const string BuiltIn = "nomad.builtin";
    public const string BuiltInDisplayName = "NOMAD Built-in Tools";
    public const string BuiltInVersion = "1.0.0";
}

/// <summary>Стан провайдера (доповнення §4: розрізняти встановлений/недоступний/вимкнений провайдер).</summary>
public static class ToolProviderStatuses
{
    /// <summary>Провайдер встановлено й він готовий до роботи.</summary>
    public const string Available = "AVAILABLE";
    /// <summary>Провайдер відомий, але його рушій/залежності не встановлено (типово для майбутніх рушіїв).</summary>
    public const string NotInstalled = "NOT_INSTALLED";
    public const string Unavailable = "UNAVAILABLE";
    public const string Disabled = "DISABLED";
    public const string Error = "ERROR";

    public static readonly string[] All = { Available, NotInstalled, Unavailable, Disabled, Error };
}

/// <summary>Опис провайдера інструментів (напр., майбутні whisper.cpp, Piper, FFmpeg, OpenCV, ONNX Runtime).</summary>
public sealed class ToolProviderDescriptor
{
    public string ProviderId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>Тип провайдера: builtin | local-engine | future.</summary>
    public string Kind { get; init; } = "local-engine";
    public string Status { get; init; } = ToolProviderStatuses.NotInstalled;
    public string StatusDetail { get; init; } = "";
    /// <summary>Можливості (capabilities), які провайдер декларує; наявність capability не означає наявності інструмента.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SupportedFormats { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExecutionModes { get; init; } = new[] { ToolExecutionModes.OneShot };
    public bool RequiresPhysicalDevice { get; init; }
    public IReadOnlyList<string> SensitiveResources { get; init; } = Array.Empty<string>();
    public bool CpuOnly { get; init; } = true;
    public int EstimatedRamMb { get; init; }
    /// <summary>Зовнішні залежності (лише опис; ядро NOMAD від них не залежить).</summary>
    public IReadOnlyList<string> ExternalDependencies { get; init; } = Array.Empty<string>();
    public bool IsBuiltIn { get; init; }
}

/// <summary>Провайдер інструментів: опис + перелік інструментів, які він надає. Підключення — лише програмно з composition root.</summary>
public interface IToolProvider
{
    ToolProviderDescriptor Descriptor { get; }
    /// <summary>Фактична готовність на цьому хості (рушій знайдено, пристрій доступний тощо).</summary>
    bool IsAvailable { get; }
    IReadOnlyList<ITool> GetTools();
}

public interface IToolProviderRegistry
{
    void Register(IToolProvider provider);
    IToolProvider? Get(string? providerId);
    bool Exists(string? providerId);
    /// <summary>Описи провайдерів з урахуванням фактичної готовності (AVAILABLE / DISABLED / UNAVAILABLE).</summary>
    IReadOnlyList<ToolProviderDescriptor> List();
    /// <summary>Чи доступний провайдер для виконання інструментів (вбудований провайдер завжди доступний).</summary>
    bool IsProviderAvailable(string? providerId);
    int Count { get; }
}

/// <summary>Реєстр провайдерів. Вбудований провайдер "nomad.builtin" присутній завжди; решта — лише після явної реєстрації.</summary>
public sealed class ToolProviderRegistry : IToolProviderRegistry
{
    private sealed class BuiltInProvider : IToolProvider
    {
        public ToolProviderDescriptor Descriptor { get; } = new()
        {
            ProviderId = ToolProviders.BuiltIn,
            DisplayName = ToolProviders.BuiltInDisplayName,
            Version = ToolProviders.BuiltInVersion,
            Kind = "builtin",
            Status = ToolProviderStatuses.Available,
            StatusDetail = "Вбудовані інструменти NOMAD (ядро, без зовнішніх залежностей).",
            Capabilities = new[] { ToolCapabilities.SystemRead, ToolCapabilities.ToolsRead, ToolCapabilities.FilesystemRead, ToolCapabilities.FilesystemWrite },
            IsBuiltIn = true,
            CpuOnly = true
        };
        public bool IsAvailable => true;
        public IReadOnlyList<ITool> GetTools() => Array.Empty<ITool>();
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, IToolProvider> _providers = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();

    public ToolProviderRegistry()
    {
        var builtIn = new BuiltInProvider();
        _providers[builtIn.Descriptor.ProviderId] = builtIn;
        _order.Add(builtIn.Descriptor.ProviderId);
    }

    public int Count
    {
        get { lock (_sync) return _providers.Count; }
    }

    public void Register(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var d = provider.Descriptor ?? throw new ArgumentException("Провайдер без опису.", nameof(provider));
        var id = (d.ProviderId ?? "").Trim();
        if (id.Length == 0 || id.Length > 80)
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                "Провайдер не має коректного Provider ID.", ErrorSeverity.High, false);
        if (string.Equals(id, ToolProviders.BuiltIn, StringComparison.OrdinalIgnoreCase))
            throw NomadException.Create(NomadErrorCodes.ToolDuplicate, ErrorCategory.Tool,
                $"Провайдер '{id}' зарезервовано вбудованим провайдером NOMAD.", ErrorSeverity.High, false);
        if (!ToolProviderStatuses.All.Contains(d.Status, StringComparer.Ordinal))
            throw NomadException.Create(NomadErrorCodes.ToolValidationFailed, ErrorCategory.Tool,
                $"Провайдер '{id}' має невідомий статус '{d.Status}'.", ErrorSeverity.High, false);
        lock (_sync)
        {
            if (_providers.ContainsKey(id))
                throw NomadException.Create(NomadErrorCodes.ToolDuplicate, ErrorCategory.Tool,
                    $"Провайдер '{id}' уже зареєстровано: повторна реєстрація заборонена.", ErrorSeverity.High, false);
            _providers[id] = provider;
            _order.Add(id);
        }
    }

    public IToolProvider? Get(string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return null;
        lock (_sync) return _providers.TryGetValue(providerId.Trim(), out var p) ? p : null;
    }

    public bool Exists(string? providerId) => Get(providerId) is not null;

    public bool IsProviderAvailable(string? providerId)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? ToolProviders.BuiltIn : providerId.Trim();
        if (string.Equals(id, ToolProviders.BuiltIn, StringComparison.Ordinal)) return true;
        var provider = Get(id);
        if (provider is null) return false;
        try
        {
            return string.Equals(provider.Descriptor.Status, ToolProviderStatuses.Available, StringComparison.Ordinal) &&
                   provider.IsAvailable;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<ToolProviderDescriptor> List()
    {
        lock (_sync)
        {
            return _order.Select(id => Describe(_providers[id])).ToList();
        }
    }

    private static ToolProviderDescriptor Describe(IToolProvider provider)
    {
        var d = provider.Descriptor;
        if (d.IsBuiltIn || string.Equals(d.ProviderId, ToolProviders.BuiltIn, StringComparison.Ordinal)) return d;
        bool ready;
        try { ready = provider.IsAvailable; }
        catch { ready = false; }
        var status = d.Status == ToolProviderStatuses.Available && !ready ? ToolProviderStatuses.Unavailable : d.Status;
        return new ToolProviderDescriptor
        {
            ProviderId = d.ProviderId, DisplayName = d.DisplayName, Version = d.Version, Kind = d.Kind, Status = status,
            StatusDetail = d.StatusDetail, Capabilities = d.Capabilities, SupportedFormats = d.SupportedFormats,
            ExecutionModes = d.ExecutionModes, RequiresPhysicalDevice = d.RequiresPhysicalDevice,
            SensitiveResources = d.SensitiveResources, CpuOnly = d.CpuOnly, EstimatedRamMb = d.EstimatedRamMb,
            ExternalDependencies = d.ExternalDependencies, IsBuiltIn = d.IsBuiltIn
        };
    }
}

// ==================== контракти даних (доповнення §7) ====================

/// <summary>
/// Контрольоване посилання на ресурс (файл, потік, пристрій, модель). Великі бінарні об'єкти
/// не копіюються між модулями: передається ідентифікатор і метадані, а не вміст.
/// </summary>
public sealed class ToolResourceReference
{
    public string ResourceId { get; init; } = "";
    public string Kind { get; init; } = ToolDataTypes.FileReference;
    public string MediaType { get; init; } = "application/octet-stream";
    /// <summary>Відносний шлях у межах контрольованої області NOMAD (якщо є).</summary>
    public string? RelativePath { get; init; }
    public long? SizeBytes { get; init; }
    public string? Sha256 { get; init; }
}

/// <summary>Опис потоку (аудіо/відео/кадрів). Самі дані потоку в ADVANCED-01E не обробляються.</summary>
public sealed class ToolStreamDescriptor
{
    public string StreamId { get; init; } = "";
    public string DataType { get; init; } = ToolDataTypes.AudioStream;
    public string MediaType { get; init; } = "";
    public int? SampleRateHz { get; init; }
    public int? Channels { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FramesPerSecond { get; init; }
    public bool IsLive { get; init; }
    /// <summary>Ідентифікатор сесії для довготривалих/потокових операцій (майбутні етапи).</summary>
    public string? SessionId { get; init; }
}

/// <summary>Посилання на фізичний пристрій (мікрофон, камера, датчик). Чутливий ресурс: окремі дозволи.</summary>
public sealed class ToolDeviceReference
{
    public string DeviceId { get; init; } = "";
    /// <summary>microphone | camera | sensor | serial | usb | ble | other</summary>
    public string Kind { get; init; } = "other";
    public string DisplayName { get; init; } = "";
    public bool IsPhysical { get; init; } = true;
    public IReadOnlyList<string> SensitiveResources { get; init; } = Array.Empty<string>();
}

/// <summary>Посилання на локальну модель (GGUF, ONNX, TFLite, SavedModel). Модель не завантажується автоматично.</summary>
public sealed class ToolModelReference
{
    public string ModelId { get; init; } = "";
    /// <summary>gguf | onnx | tflite | savedmodel | other</summary>
    public string Format { get; init; } = "";
    public string? RelativePath { get; init; }
    public long? SizeBytes { get; init; }
    public string? RequiredRuntime { get; init; }
}

/// <summary>Результат виявлення об'єкта/обличчя/жесту (координати відносно кадру, достовірність).</summary>
public sealed class ToolDetectionResult
{
    public string Label { get; init; } = "";
    public double Confidence { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public long? FrameIndex { get; init; }
    public ToolResourceReference? SourceReference { get; init; }
}

/// <summary>Типи майбутніх подій сприйняття (доповнення §9). На етапі ADVANCED-01E не генеруються.</summary>
public static class ToolPerceptionEventTypes
{
    public const string SpeechDetected = "SpeechDetected";
    public const string SpeechRecognized = "SpeechRecognized";
    public const string VoiceCommandRecognized = "VoiceCommandRecognized";
    public const string SoundDetected = "SoundDetected";
    public const string MotionDetected = "MotionDetected";
    public const string ObjectDetected = "ObjectDetected";
    public const string ObjectTracked = "ObjectTracked";
    public const string FaceDetected = "FaceDetected";
    public const string FaceRecognized = "FaceRecognized";
    public const string GestureDetected = "GestureDetected";
    public const string CameraConnected = "CameraConnected";
    public const string CameraDisconnected = "CameraDisconnected";
    public const string AudioDeviceConnected = "AudioDeviceConnected";
    public const string AudioDeviceDisconnected = "AudioDeviceDisconnected";
    public const string VideoAnalysisCompleted = "VideoAnalysisCompleted";

    public static readonly string[] All =
    {
        SpeechDetected, SpeechRecognized, VoiceCommandRecognized, SoundDetected, MotionDetected, ObjectDetected,
        ObjectTracked, FaceDetected, FaceRecognized, GestureDetected, CameraConnected, CameraDisconnected,
        AudioDeviceConnected, AudioDeviceDisconnected, VideoAnalysisCompleted
    };
}

/// <summary>Структура майбутньої події сприйняття (доповнення §9). Не містить сирих біометричних шаблонів чи медіаданих.</summary>
public sealed class ToolPerceptionEvent
{
    public string EventId { get; init; } = "";
    public string EventType { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public string Source { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string? SessionId { get; init; }
    /// <summary>Рівень достовірності 0..1 (якісна оцінка, не гарантія).</summary>
    public double Confidence { get; init; }
    public JsonObject? Data { get; init; }
    public ToolResourceReference? SourceReference { get; init; }
    /// <summary>Дозвіл, потрібний для події (наприклад, microphone.access).</summary>
    public string RequiredPermission { get; init; } = PermissionScopes.None;
    /// <summary>Строк зберігання події (секунди); 0 — не зберігати.</summary>
    public int RetentionSeconds { get; init; }
}

// ==================== каталог можливостей (доповнення §4) ====================

/// <summary>Простір імен capabilities. Наявність у каталозі не означає, що інструмент реалізовано.</summary>
public static class ToolCapabilityNamespaces
{
    public const string System = "system";
    public const string Filesystem = "filesystem";
    public const string Archive = "archive";
    public const string Network = "network";
    public const string Software = "software";
    public const string Process = "process";
    public const string GUI = "gui";
    public const string IoT = "iot";
    public const string Tools = "tools";
    public const string Audio = "audio";
    public const string Speech = "speech";
    public const string Camera = "camera";
    public const string Vision = "vision";
    public const string Video = "video";
    public const string Perception = "perception";
    public const string MachineLearning = "ml";

    /// <summary>Простори імен, зарезервовані для майбутнього Perception Engine.</summary>
    public static readonly string[] PerceptionNamespaces = { Audio, Speech, Camera, Vision, Video, Perception, MachineLearning };

    public static string NamespaceOf(string? capability)
    {
        var c = (capability ?? "").Trim();
        var dot = c.IndexOf('.');
        return dot > 0 ? c[..dot].ToLowerInvariant() : c.ToLowerInvariant();
    }

    public static bool IsPerceptionCapability(string? capability) =>
        PerceptionNamespaces.Contains(NamespaceOf(capability), StringComparer.Ordinal);
}

/// <summary>
/// Статуси можливості (доповнення §4): розрізняємо заплановану можливість, зареєстрований інструмент,
/// встановлений провайдер, доступний інструмент, активний інструмент і заблокований інструмент.
/// </summary>
public static class ToolCapabilityStatuses
{
    public const string Planned = "PLANNED";
    public const string Registered = "REGISTERED";
    public const string ProviderInstalled = "PROVIDER_INSTALLED";
    public const string Available = "AVAILABLE";
    public const string Active = "ACTIVE";
    public const string Blocked = "BLOCKED";

    public static readonly string[] All = { Planned, Registered, ProviderInstalled, Available, Active, Blocked };
}

/// <summary>Визначення можливості в каталозі.</summary>
public sealed class ToolCapabilityDefinition
{
    public string Name { get; init; } = "";
    public string Namespace { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>true — можливість оголошена для майбутніх етапів (Perception Readiness), ще не реалізована.</summary>
    public bool Planned { get; init; }
}

/// <summary>Обчислений стан можливості на цьому хості.</summary>
public sealed class ToolCapabilityStatusInfo
{
    public string Capability { get; init; } = "";
    public string Namespace { get; init; } = "";
    public string Title { get; init; } = "";
    public string Status { get; init; } = ToolCapabilityStatuses.Planned;
    public bool Planned { get; init; }
    public bool Registered { get; init; }
    public bool ProviderInstalled { get; init; }
    public bool Available { get; init; }
    public bool Active { get; init; }
    public bool Blocked { get; init; }
    public IReadOnlyList<string> Tools { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Providers { get; init; } = Array.Empty<string>();
    public string Detail { get; init; } = "";
}

/// <summary>
/// Каталог можливостей NOMAD: реалізовані простори імен ADVANCED-01E та заплановані простори
/// майбутнього NOMAD Perception Engine. Статус обчислюється з фактичного стану реєстру,
/// провайдерів і політики — каталог не робить можливість доступною.
/// </summary>
public static class ToolCapabilityCatalog
{
    private static ToolCapabilityDefinition Def(string name, string title, bool planned = false) => new()
    {
        Name = name,
        Namespace = ToolCapabilityNamespaces.NamespaceOf(name),
        Title = title,
        Planned = planned
    };

    public static readonly IReadOnlyList<ToolCapabilityDefinition> All = new[]
    {
        // Реалізовано / задекларовано для інструментів ADVANCED-01E.
        Def("tools.read", "Перегляд інструментів і можливостей"),
        Def("system.read", "Читання системної інформації"),
        Def("system.modify", "Зміна системних налаштувань (не виконується)"),
        Def("filesystem.read", "Читання файлів і метаданих у робочій області"),
        Def("filesystem.write", "Запис, копіювання, переміщення та перейменування"),
        Def("filesystem.delete", "Кошик NOMAD: переміщення та відновлення"),
        Def("archive.read", "Перегляд і перевірка архівів (ZIP/TAR/GZIP)"),
        Def("archive.extract", "Розпакування архівів (ZIP/TAR/GZIP)"),
        Def("archive.create", "Створення архівів (ZIP/TAR/GZIP)"),
        // ADVANCED-01G.1: каркас веб-модуля (лише явно позначений mock; реальний транспорт не реалізовано).
        Def("web.status", "Стан веб-модуля (каркас ADVANCED-01G.1)"),
        Def("web.search", "Вебпошук (каркас: mock-провайдер, не реальний пошук)"),
        Def("web.fetch", "Читання вебсторінки (каркас: mock-провайдер / перевірки безпеки для майбутнього транспорту)"),
        Def("network.read", "Мережеве читання (не виконується)"),
        Def("network.download", "Завантаження з мережі (не виконується)"),
        Def("network.modify", "Зміна мережевих налаштувань (не виконується)"),
        Def("software.install", "Встановлення програм (не виконується)"),
        Def("software.uninstall", "Видалення програм (не виконується)"),
        Def("process.start", "Запуск процесів (не виконується)"),
        Def("process.stop", "Зупинка процесів (не виконується)"),
        Def("gui.read", "Читання GUI (майбутній Computer Use)"),
        Def("gui.interact", "Взаємодія з GUI (майбутній Computer Use)"),
        Def("iot.read", "Читання IoT-пристроїв (майбутній етап)"),
        Def("iot.write", "Керування IoT-пристроями (майбутній етап)"),

        // Заплановані простори імен Perception Engine (доповнення §4.1–4.7).
        Def("audio.devices.list", "Перелік аудіопристроїв", true),
        Def("audio.capture", "Захоплення аудіо", true),
        Def("audio.record", "Запис аудіо", true),
        Def("audio.play", "Відтворення аудіо", true),
        Def("audio.stop", "Зупинка аудіо", true),
        Def("audio.read", "Читання аудіофайлів", true),
        Def("audio.analyze", "Аналіз аудіо", true),
        Def("audio.convert", "Конвертація аудіо", true),
        Def("audio.metadata", "Метадані аудіо", true),

        Def("speech.recognize", "Розпізнавання мовлення", true),
        Def("speech.transcribe", "Транскрибування мовлення", true),
        Def("speech.synthesize", "Синтез мовлення", true),
        Def("speech.detect_language", "Визначення мови мовлення", true),
        Def("speech.detect_activity", "Виявлення мовленнєвої активності (VAD)", true),
        Def("speech.translate", "Переклад мовлення", true),

        Def("camera.devices.list", "Перелік камер", true),
        Def("camera.info", "Інформація про камеру", true),
        Def("camera.capture", "Фотографування з камери", true),
        Def("camera.stream", "Відеопотік із камери", true),
        Def("camera.record", "Запис із камери", true),
        Def("camera.stop", "Зупинка камери", true),

        Def("vision.image.read", "Читання зображення", true),
        Def("vision.image.analyze", "Аналіз зображення", true),
        Def("vision.object.detect", "Виявлення об'єктів", true),
        Def("vision.object.classify", "Класифікація об'єктів", true),
        Def("vision.object.track", "Відстеження об'єктів", true),
        Def("vision.face.detect", "Виявлення облич", true),
        Def("vision.face.recognize", "Розпізнавання осіб (вимкнено за замовчуванням)", true),
        Def("vision.face.match", "Порівняння облич", true),
        Def("vision.motion.detect", "Виявлення руху", true),
        Def("vision.gesture.detect", "Розпізнавання жестів", true),
        Def("vision.pose.detect", "Оцінка пози", true),
        Def("vision.ocr", "Розпізнавання тексту (OCR)", true),

        Def("video.read", "Читання відео", true),
        Def("video.metadata", "Метадані відео", true),
        Def("video.frame.extract", "Витягування кадрів", true),
        Def("video.frames.analyze", "Аналіз кадрів", true),
        Def("video.object.track", "Відстеження об'єктів у відео", true),
        Def("video.motion.detect", "Виявлення руху у відео", true),
        Def("video.convert", "Конвертація відео", true),
        Def("video.play", "Відтворення відео", true),
        Def("video.record", "Запис відео", true),

        Def("perception.events.subscribe", "Підписка на події сприйняття", true),
        Def("perception.events.read", "Читання подій сприйняття", true),
        Def("perception.events.publish", "Публікація подій сприйняття", true),
        Def("perception.session.start", "Запуск сесії сприйняття", true),
        Def("perception.session.stop", "Зупинка сесії сприйняття", true),
        Def("perception.session.status", "Стан сесії сприйняття", true),

        Def("ml.models.list", "Перелік локальних моделей", true),
        Def("ml.models.info", "Інформація про модель", true),
        Def("ml.models.load", "Завантаження моделі", true),
        Def("ml.models.unload", "Вивантаження моделі", true),
        Def("ml.inference", "Локальний інференс", true),
        Def("ml.runtime.info", "Інформація про ML-рушій", true)
    };

    private static readonly Dictionary<string, ToolCapabilityDefinition> ByName =
        All.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);

    public static bool IsKnown(string? capability) =>
        !string.IsNullOrWhiteSpace(capability) && ByName.ContainsKey(capability.Trim());

    public static ToolCapabilityDefinition? Get(string? capability) =>
        string.IsNullOrWhiteSpace(capability) ? null : (ByName.TryGetValue(capability.Trim(), out var d) ? d : null);

    public static int PlannedCount => All.Count(d => d.Planned);

    /// <summary>
    /// Обчислює фактичний стан кожної можливості. Жодних припущень: якщо інструмент не зареєстровано,
    /// можливість лишається PLANNED; якщо політика забороняє — BLOCKED; якщо провайдер лише зареєстрований,
    /// але не встановлений — PROVIDER_INSTALLED не ставиться (лише Available-провайдер).
    /// </summary>
    public static IReadOnlyList<ToolCapabilityStatusInfo> Evaluate(IToolRegistry registry, IToolProviderRegistry? providers,
        IToolPermissionPolicy? policy, Func<string, bool>? isActiveTool = null)
    {
        var descriptors = registry.List();
        var providerList = providers?.List() ?? Array.Empty<ToolProviderDescriptor>();
        var names = new List<string>();
        foreach (var d in All) names.Add(d.Name);
        foreach (var d in descriptors)
            foreach (var c in d.Capabilities)
                if (!names.Contains(c, StringComparer.OrdinalIgnoreCase)) names.Add(c);
        foreach (var p in providerList)
            foreach (var c in p.Capabilities)
                if (!names.Contains(c, StringComparer.OrdinalIgnoreCase)) names.Add(c);

        var result = new List<ToolCapabilityStatusInfo>(names.Count);
        foreach (var name in names)
        {
            var def = Get(name);
            var tools = descriptors.Where(d => d.Capabilities.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
            var declaringProviders = providerList.Where(p => p.Capabilities.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
            var installedProviders = declaringProviders
                .Where(p => string.Equals(p.Status, ToolProviderStatuses.Available, StringComparison.Ordinal))
                .Select(p => p.ProviderId).ToList();

            bool blockedAny = false, availableAny = false, activeAny = false;
            foreach (var t in tools)
            {
                var allowed = policy is null || policy.Evaluate(t, new ToolRequest { ToolId = t.ToolId }).Allowed;
                // Availability==AVAILABLE вже враховує політику (BLOCKED), Enabled і готовність провайдера.
                var callable = allowed && t.Enabled && string.Equals(t.Availability, ToolAvailability.Available, StringComparison.Ordinal);
                if (!allowed) blockedAny = true;
                if (callable)
                {
                    availableAny = true;
                    if (isActiveTool is not null && isActiveTool(t.ToolId)) activeAny = true;
                }
            }

            string status;
            string detail;
            if (tools.Count == 0)
            {
                if (installedProviders.Count > 0)
                {
                    status = ToolCapabilityStatuses.ProviderInstalled;
                    detail = "Провайдер зареєстровано й доступно, але інструмент ще не зареєстровано.";
                }
                else if (declaringProviders.Count > 0)
                {
                    status = ToolCapabilityStatuses.Planned;
                    detail = "Провайдер оголошує можливість, але він не встановлений/недоступний; інструмент не зареєстровано.";
                }
                else
                {
                    status = ToolCapabilityStatuses.Planned;
                    detail = def is { Planned: true } ? "Запланована можливість майбутнього етапу; інструмент не реалізовано." : "Інструмент не зареєстровано.";
                }
            }
            else if (activeAny)
            {
                status = ToolCapabilityStatuses.Active;
                detail = "Інструмент виконується.";
            }
            else if (availableAny)
            {
                status = ToolCapabilityStatuses.Available;
                detail = "Інструмент зареєстровано, увімкнено й дозволено політикою.";
            }
            else if (blockedAny && tools.All(t => !policy!.Evaluate(t, new ToolRequest { ToolId = t.ToolId }).Allowed))
            {
                status = ToolCapabilityStatuses.Blocked;
                detail = "Інструмент зареєстровано, але політика забороняє його виконання на цьому етапі.";
            }
            else
            {
                status = ToolCapabilityStatuses.Registered;
                detail = "Інструмент зареєстровано, але він вимкнений або недоступний на цьому хості.";
            }

            result.Add(new ToolCapabilityStatusInfo
            {
                Capability = def?.Name ?? name,
                Namespace = ToolCapabilityNamespaces.NamespaceOf(def?.Name ?? name),
                Title = def?.Title ?? "",
                Status = status,
                Planned = def?.Planned ?? ToolCapabilityNamespaces.IsPerceptionCapability(name),
                Registered = tools.Count > 0,
                ProviderInstalled = installedProviders.Count > 0,
                Available = availableAny,
                Active = activeAny,
                Blocked = status == ToolCapabilityStatuses.Blocked,
                Tools = tools.Select(t => t.ToolId).ToList(),
                Providers = declaringProviders.Select(p => p.ProviderId).ToList(),
                Detail = detail
            });
        }
        return result;
    }
}
