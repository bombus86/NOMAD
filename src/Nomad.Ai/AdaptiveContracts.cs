namespace Nomad.Ai;

/// <summary>
/// Оцінка потреби моделі в RAM для адаптивного керування ресурсами (RESOURCE-01).
/// Available=false — потребу неможливо оцінити (модель не налаштована/не знайдена); рішення про ресурси не приймається.
/// </summary>
public sealed record ModelMemoryPlan(
    bool Available,
    bool Running,
    string? ModelName,
    int EstimateMb,
    string? UnavailableReason = null);

/// <summary>
/// Керування життєвим циклом локальної LLM для адаптивного режиму (RESOURCE-01):
/// оцінка пам'яті поточної/наступної моделі та звільнення RAM без позначки «зупинено користувачем».
/// </summary>
public interface IAdaptiveLlmControl
{
    ModelMemoryPlan GetMemoryPlan();
    bool ReleaseForResources(string reason);
    /// <summary>Фіксує контрольовану відмову запуску LLM (недостатньо RAM) як останню помилку провайдера.</summary>
    void RecordResourceRefusal(string message);
}

/// <summary>Керування життєвим циклом embedding-моделі для адаптивного режиму (RESOURCE-01).</summary>
public interface IAdaptiveEmbeddingControl
{
    ModelMemoryPlan GetMemoryPlan();
    bool ReleaseForResources(string reason);
}

/// <summary>Провайдер моделі, який уміє коректно звільняти свій процес на вимогу адаптивного режиму.</summary>
public interface IResourceReleasableModel
{
    bool ReleaseForResources(string reason);
}

/// <summary>Єдина формула орієнтовної потреби моделі в RAM (МБ) для LLM і embedding.</summary>
public static class AdaptiveMemoryEstimate
{
    public static int EstimateMb(long sizeBytes) => (int)Math.Ceiling(sizeBytes / 1048576.0 * 1.15) + 128;
}
