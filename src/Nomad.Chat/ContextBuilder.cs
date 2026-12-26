namespace Nomad.Chat;

/// <summary>
/// Обмеження активного контексту розмови. Затверджений ліміт CORE-01: maxHistoryTokens = 2048.
/// Оскільки токенізатор моделі не підключений, використовується одиниця «умовні токени»
/// (token-equivalents): 1 умовний токен ≈ 4 символи, ceil(chars / 4) + 4 на повідомлення.
/// Це НЕ точний підрахунок токенів. Повна історія розмови завжди зберігається в SQLite.
/// </summary>
public static class ContextBuilder
{
    public const int DefaultMaxHistoryTokens = 2048;

    public const string UnitNote =
        "Умовні токени (token-equivalents): оцінка 1 токен ≈ 4 символи, ceil(chars/4) + 4 на повідомлення. " +
        "Це не точний підрахунок токенів моделі (токенізатор не підключено).";

    public static int EstimateTokens(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : (text.Length + 3) / 4 + 4;

    public sealed record ContextBuildResult(IReadOnlyList<ChatMessage> Messages, ContextInfo Info);

    /// <summary>Відбирає найновіші повідомлення, доки оцінка не перевищить ліміт. Найновіше включається завжди.</summary>
    public static ContextBuildResult Build(IReadOnlyList<ChatMessage> activeMessages, int maxHistoryTokens = DefaultMaxHistoryTokens)
    {
        var selected = new List<ChatMessage>();
        var total = 0;
        for (var i = activeMessages.Count - 1; i >= 0; i--)
        {
            var message = activeMessages[i];
            var estimate = EstimateTokens(message.Content);
            if (selected.Count > 0 && total + estimate > maxHistoryTokens) break;
            selected.Add(message);
            total += estimate;
            if (total >= maxHistoryTokens) break;
        }
        selected.Reverse();

        var info = new ContextInfo
        {
            MaxHistoryTokens = maxHistoryTokens,
            EstimatedTokens = total,
            IncludedMessages = selected.Count,
            TotalActiveMessages = activeMessages.Count,
            UnitNote = UnitNote
        };
        return new ContextBuildResult(selected, info);
    }
}
