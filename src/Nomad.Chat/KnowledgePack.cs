using System.Reflection;
using System.Text.Json;

namespace Nomad.Chat;

public sealed record KnowledgePackEntry(
    string Id, string Title, string Kind, string Topic, string Language, string Path,
    string[] Related, string Reference, int Version, string Edited, string[] Aliases);

/// <summary>Каталог авторських матеріалів, вбудований у portable-збірку.</summary>
public static class KnowledgePack
{
    private static readonly Lazy<IReadOnlyList<KnowledgePackEntry>> Catalog = new(LoadCatalog);
    public static IReadOnlyList<KnowledgePackEntry> Entries => Catalog.Value;
    private static readonly Lazy<Dictionary<string, KnowledgePackEntry>> ById = new(
        () => Entries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase));
    public static KnowledgePackEntry? Find(string id) => ById.Value.GetValueOrDefault(id);

    private static IReadOnlyList<KnowledgePackEntry> LoadCatalog()
    {
        using var stream = typeof(KnowledgePack).Assembly.GetManifestResourceStream("Nomad.Knowledge.Catalog.json")
            ?? throw new InvalidOperationException("Відсутній вбудований каталог знань.");
        var entries = JsonSerializer.Deserialize<List<KnowledgePackEntry>>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Порожній каталог знань.");
        if (entries.Any(e => !e.Id.StartsWith("KB-", StringComparison.Ordinal) ||
                             !e.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ||
            entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            throw new InvalidOperationException("Некоректні ID каталогу знань.");
        return entries;
    }

    public static KnowledgePackEntry? FindQuestion(string question, bool titleOnly = false)
    {
        static string Normalize(string s) => string.Join(" ", System.Text.RegularExpressions.Regex
            .Matches(s.ToLowerInvariant().Replace("’", "\u0027").Replace("ʼ", "\u0027"), @"[\p{L}\p{N}]+")
            .Select(m => m.Value));
        var key = Normalize(question);
        if (key.Length == 0) return null;
        return Entries.FirstOrDefault(e => Normalize(e.Title) == key ||
            (!titleOnly && e.Kind is "FAQ" or "WIKI" && e.Aliases.Any(a => Normalize(a) == key)));
    }

    public static string FaqAnswer(string content)
    {
        var first = content.IndexOf('\n');
        if (first < 0) return content.Trim();
        var end = content.IndexOf("\n## ", first, StringComparison.Ordinal);
        return (end < 0 ? content[(first + 1)..] : content[(first + 1)..end]).Trim();
    }

    public static string ReadContent(KnowledgePackEntry entry)
    {
        using var stream = typeof(KnowledgePack).Assembly.GetManifestResourceStream(
            $"Nomad.Knowledge.Content.{entry.Id}.md")
            ?? throw new InvalidOperationException($"Відсутній матеріал {entry.Id}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
