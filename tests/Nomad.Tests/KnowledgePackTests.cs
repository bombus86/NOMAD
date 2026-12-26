using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;

namespace Nomad.Tests;

public sealed class KnowledgePackTests
{
    [Fact]
    public void Catalog_HasRealContentAndValidLinks()
    {
        var entries = KnowledgePack.Entries;
        Assert.Equal(221, entries.Count);
        Assert.Equal(17, entries.Select(e => e.Topic).Distinct().Count());
        Assert.Equal(51, entries.Count(e => e.Kind == "MANUALS"));
        Assert.Equal(85, entries.Count(e => e.Kind == "FAQ"));
        foreach (var entry in entries)
        {
            Assert.True(KnowledgePack.ReadContent(entry).Length > 100, entry.Id);
            Assert.All(entry.Related, id => Assert.NotNull(KnowledgePack.Find(id)));
        }
    }

    [Fact]
    public async Task Seed_Search_Commands_And_Tools_WorkOffline()
    {
        using var ws = new TestWorkspace("knowledge-pack");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        Assert.Equal(221, app.Knowledge.ListDocuments().Count(d => KnowledgePack.Find(d.Id) is not null));
        foreach (var query in new[] { "Як перевірити вільне місце Linux?", "How to check free disk space on Linux?", "Как проверить свободное место Linux?" })
        {
            var hit = Assert.Single(app.Knowledge.SearchFtsOnly(query).Results);
            Assert.Equal("KB-OS-F-01", hit.DocumentId);
            Assert.Contains("df -h", hit.Snippet);
        }
        Assert.Equal("KB-OS-F-01", Assert.Single(app.Knowledge.SearchFtsOnly("Як дізнатися скільки вільного місця на диску Linux?").Results).DocumentId);
        Assert.Equal("KB-SYSADMIN-F-01", Assert.Single(app.Knowledge.SearchFtsOnly("Як перевірити DNS на сервері?").Results).DocumentId);
        Assert.Contains("відновіть", Assert.Single(app.Knowledge.SearchFtsOnly("Як перевірити резервну копію?").Results).Snippet);
        Assert.Equal("KB-BLENDER-W-01", Assert.Single(app.Knowledge.SearchFtsOnly("Що таке UV-розгортка?").Results).DocumentId);
        var chat = await app.ChatService.SendAsync(null, "Як дізнатися скільки вільного місця на диску Linux?", null, null);
        Assert.Contains("df -h", chat.AssistantMessage!.Content);
        Assert.Contains(chat.Sources, s => s.DocumentId == "KB-OS-F-01");
        Assert.Contains("85", app.ChatService.ExecuteCommand(null, "/kb stats").Text);
        Assert.Contains("KB-OS-F-01", app.ChatService.ExecuteCommand(null, "/faq").Text);
        Assert.Contains("df -h", app.ChatService.ExecuteCommand(null, "/kb open KB-OS-F-01").Text);
        Assert.Contains("https://", app.ChatService.ExecuteCommand(null, "/kb sources KB-OS-F-01").Text);
        Assert.Contains("KB-OS-M-01", app.ChatService.ExecuteCommand(null, "/kb related KB-OS-F-01").Text);
        var user = app.Knowledge.Import("notes.md", "Мої нотатки", "Унікальний запис користувача про тестовий сервер.", "uk", "USER");
        Assert.True(user.Success);
        app.Knowledge.SeedBuiltIn();
        Assert.NotNull(app.Knowledge.GetDocument(user.Document!.Id));
        Assert.True(app.Knowledge.RebuildFullTextIndex() > 0);
        Assert.Equal("KB-OS-F-01", Assert.Single(app.Knowledge.SearchFtsOnly("How to check free disk space on Linux?").Results).DocumentId);
        var result = await app.ToolBroker!.ExecuteAsync(new ToolRequestInput
        {
            ToolId = "kb.search", Parameters = new JsonObject { ["query"] = "Як перевірити вільне місце Linux?" }
        });
        Assert.True(result.Success, result.Message);
    }
}

