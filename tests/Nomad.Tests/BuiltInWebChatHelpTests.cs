using Nomad.Chat;
using Xunit;

namespace Nomad.Tests;

public sealed class BuiltInWebChatHelpTests
{
    [Theory]
    [InlineData("builtin:uk:commands")]
    [InlineData("builtin:ru:commands")]
    [InlineData("builtin:en:commands")]
    public void CommandReference_ExplainsHowToOpenWebChat(string id)
    {
        var doc = Assert.Single(BuiltInKnowledge.Documents, d => d.Id == id);
        Assert.Contains("Start.bat", doc.Content);
        Assert.Contains("WEB CHAT", doc.Content);
    }
}
