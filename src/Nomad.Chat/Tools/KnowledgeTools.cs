using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Ai;

namespace Nomad.Chat.Tools;

public sealed class KnowledgeSearchTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "kb.search", Name = "Пошук знань", Version = "1.0.0",
        Description = "Пошук у локальній базі знань через FTS5 без LLM.",
        Category = ToolCategories.System, Capabilities = new[] { ToolCapabilities.SystemRead },
        RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None,
        InputSchema = new[] { new ToolParameterDescriptor { Name = "query", Type = "string", Required = true, MaxLength = 500, Description = "Текст запиту" } },
        OutputSchema = new[] { "query", "count", "results" }, TimeoutMs = 10000,
        ActionDescription = "Пошук локальних знань", ExpectedResult = "Список фрагментів із джерелами"
    };
    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = ToolParameters.GetString(request.Parameters, "query");
        if (string.IsNullOrWhiteSpace(query))
            return Task.FromResult(ToolExecutionOutcome.Fail(ToolErrorCodes.ToolUnavailable, "Потрібен текст запиту."));
        var kb = new KnowledgeBaseService(context.Database, context.Paths, context.Log, context.Config.Chat);
        var result = kb.SearchFtsOnly(query, Math.Min(10, Math.Max(1, context.Settings.MaxResultItems)));
        return Task.FromResult(ToolExecutionOutcome.Ok(JsonSerializer.SerializeToNode(result), $"Знайдено: {result.Count}"));
    }
}

public sealed class KnowledgeOpenTool : ITool
{
    public ToolDescriptor Descriptor { get; } = new()
    {
        ToolId = "kb.open", Name = "Відкрити знання", Version = "1.0.0",
        Description = "Читає локальний документ за ID.",
        Category = ToolCategories.System, Capabilities = new[] { ToolCapabilities.SystemRead },
        RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None,
        InputSchema = new[] { new ToolParameterDescriptor { Name = "id", Type = "string", Required = true, MaxLength = 120, Description = "ID документа" } },
        OutputSchema = new[] { "document" }, TimeoutMs = 5000,
        ActionDescription = "Прочитати локальний документ", ExpectedResult = "Документ із джерелом"
    };
    public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = ToolParameters.GetString(request.Parameters, "id");
        var kb = new KnowledgeBaseService(context.Database, context.Paths, context.Log, context.Config.Chat);
        var doc = string.IsNullOrWhiteSpace(id) ? null : kb.GetDocument(id, includeContent: true);
        return Task.FromResult(doc is null
            ? ToolExecutionOutcome.Fail(ToolErrorCodes.ToolUnavailable, "Документ не знайдено.")
            : ToolExecutionOutcome.Ok(new JsonObject { ["document"] = JsonSerializer.SerializeToNode(doc) }, doc.Title));
    }
}
