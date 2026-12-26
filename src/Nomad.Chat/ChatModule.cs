namespace Nomad.Chat;

/// <summary>Стан компонента NOMAD CHAT для /status. Не приховує незавершені функції.</summary>
public sealed record ChatComponentInfo(string Name, string Status, string Detail);

/// <summary>
/// NOMAD CHAT (MEMORY-01): спільна логіка чату для WEB CHAT і CLI CHAT.
/// Діалоги, повідомлення, команди, базові відповіді без LLM, контекст, база знань,
/// довготривала пам'ять (через <see cref="MemoryService"/>) і переклад (NOMAD Translation Engine, ADVANCED-01D) реалізовані у <see cref="ChatService"/>.
/// </summary>
public sealed class ChatModule
{
    public const string ComponentName = "chat";

    public ChatComponentInfo GetStatus() => new(
        ComponentName,
        "READY",
        "NOMAD CHAT (AI-LOCAL-01): діалоги, історія, команди, базові відповіді без LLM (наміри uk/ru/en), " +
        "активний контекст до 2048 умовних токенів із уточненнями, база знань (SQLite FTS5), " +
        "довготривала пам'ять (записи, чернетки, пошук, Memory Context, системна ідентичність), " +
        "локальна LLM через ILlmProvider (llama.cpp, GGUF) із відкатом на базовий режим. " +
        "Переклад — NOMAD Translation Engine (uk/ru/en, визначення мови, 6 напрямків, локальна LLM; без рушія — чесна відмова TRANSLATION_ENGINE_UNAVAILABLE; хмара заборонена).");
}
