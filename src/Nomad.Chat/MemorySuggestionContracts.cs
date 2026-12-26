namespace Nomad.Chat;

/// <summary>
/// Категорії пропозицій пам'яті (ADVANCED-01C §4). Це класифікація детектора фактів;
/// під час затвердження вона відображається на наявні категорії MEMORY-01 (див. ToMemoryCategory),
/// щоб не створювати несумісну систему категорій пам'яті.
/// </summary>
public static class MemorySuggestionCategories
{
    public const string Profile = "PROFILE";
    public const string Preference = "PREFERENCE";
    public const string Language = "LANGUAGE";
    public const string Hardware = "HARDWARE";
    public const string Software = "SOFTWARE";
    public const string Project = "PROJECT";
    public const string Workflow = "WORKFLOW";
    public const string Skill = "SKILL";
    public const string Interest = "INTEREST";
    public const string Constraint = "CONSTRAINT";
    public const string Goal = "GOAL";
    public const string Decision = "DECISION";

    public static readonly string[] All =
    {
        Profile, Preference, Language, Hardware, Software, Project,
        Workflow, Skill, Interest, Constraint, Goal, Decision
    };

    /// <summary>Відображення категорії пропозиції на категорію запису MEMORY-01 (USER/PROJECT/PREFERENCE/EVENT).</summary>
    public static string ToMemoryCategory(string? suggestionCategory) => (suggestionCategory ?? "").Trim().ToUpperInvariant() switch
    {
        Preference or Language or Constraint => MemoryCategories.Preference,
        Project or Workflow or Goal or Decision => MemoryCategories.Project,
        Profile or Hardware or Software or Skill or Interest => MemoryCategories.User,
        _ => MemoryCategories.User
    };

    /// <summary>Зворотне відображення категорії MEMORY-01 у категорію пропозиції (для зовнішніх джерел).</summary>
    public static string FromMemoryCategory(string? memoryCategory) => (memoryCategory ?? "").Trim().ToUpperInvariant() switch
    {
        MemoryCategories.Project => Project,
        MemoryCategories.Preference => Preference,
        MemoryCategories.Event => Profile,
        MemoryCategories.User => Profile,
        _ => Profile
    };

    public static bool IsKnown(string? category) =>
        All.Contains((category ?? "").Trim().ToUpperInvariant());
}

public static class MemorySuggestionStatuses
{
    public const string Draft = "DRAFT";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public static readonly string[] All = { Draft, Approved, Rejected };
}

public static class MemoryConfidenceLevels
{
    public const string Low = "LOW";
    public const string Medium = "MEDIUM";
    public const string High = "HIGH";
    public static readonly string[] All = { Low, Medium, High };
}

public static class MemorySuggestionSources
{
    public const string UserMessage = "user_message";
    public const string Orchestrator = "orchestrator";
}

public static class MemoryConflictActions
{
    public const string KeepOld = "keep_old";
    public const string Replace = "replace";
    public const string KeepBoth = "keep_both";
    public static readonly string[] All = { KeepOld, Replace, KeepBoth };
}

/// <summary>
/// Пропозиція зберегти факт у пам'яті (ADVANCED-01C §8). Ніколи не є підтвердженим записом пам'яті,
/// доки користувач явно не затвердить її (тоді створюється запис MEMORY-01).
/// </summary>
public sealed record MemorySuggestionRecord
{
    public string Id { get; init; } = "";
    public string Content { get; init; } = "";
    public string Title { get; init; } = "";
    public string Category { get; init; } = MemorySuggestionCategories.Profile;
    public string Status { get; init; } = MemorySuggestionStatuses.Draft;
    public string Confidence { get; init; } = MemoryConfidenceLevels.Medium;
    public double ConfidenceScore { get; init; }
    public string SourceType { get; init; } = MemorySuggestionSources.UserMessage;
    public string? SourceMessageId { get; init; }
    public string? ConversationId { get; init; }
    /// <summary>Текст повідомлення-джерела (обирається з messages за посиланням, не дублюється в БД).</summary>
    public string SourceText { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string? DuplicateOf { get; init; }
    public string? DuplicateKind { get; init; }
    public string? ConflictWith { get; init; }
    public string? ConflictReason { get; init; }
    public string? ConflictOldFact { get; init; }
    public string? DecisionAt { get; init; }
    public string? DecisionReason { get; init; }
    public string? MemoryId { get; init; }
    /// <summary>Категорія запису MEMORY-01, яка буде створена після підтвердження.</summary>
    public string TargetMemoryCategory => MemorySuggestionCategories.ToMemoryCategory(Category);
}

public sealed class MemorySuggestionListResponse
{
    public IReadOnlyList<MemorySuggestionRecord> Suggestions { get; init; } = Array.Empty<MemorySuggestionRecord>();
    public int Count { get; init; }
    public int Draft { get; init; }
    public int Conflicts { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>Стисла статистика пропозицій для статусу Orchestrator, /status і WEB (без приватного вмісту).</summary>
public sealed record MemorySuggestionSummary(string Status, int Total, int Draft, int Approved, int Rejected, int Conflicts,
    IReadOnlyList<string>? RefusedCategories = null);

/// <summary>Результат одного запуску детектора для повідомлення користувача.</summary>
public sealed class MemorySuggestionOutcome
{
    public bool Enabled { get; init; } = true;
    public bool PrivacyBlocked { get; init; }
    public string? PrivacyReason { get; init; }
    public string? SkipReason { get; init; }
    public IReadOnlyList<MemorySuggestionRecord> Created { get; init; } = Array.Empty<MemorySuggestionRecord>();
    public MemorySuggestionRecord? DuplicateOfExisting { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    public bool CreatedAny => Created.Count > 0;
}
