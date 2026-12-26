using Nomad.Chat;
using Xunit;

namespace Nomad.Tests;

/// <summary>POST-01G3 аудит, дефект D-1: заголовок /help має відображати фактичний стан LLM, а не завжди «базовий режим».</summary>
public sealed class HelpTextTests
{
    [Theory]
    [InlineData(ChatLanguages.Ukrainian, "NOMAD CHAT — базовий режим (без LLM)")]
    [InlineData(ChatLanguages.Russian, "NOMAD CHAT — базовый режим (без LLM)")]
    [InlineData(ChatLanguages.English, "NOMAD CHAT — basic mode (no LLM)")]
    public void Help_WithoutLlm_StatesBaseMode(string lang, string expectedHeader)
    {
        foreach (var status in new[] { null, "", "NOT CONFIGURED", "not configured" })
        {
            var help = ChatTexts.Help(lang, status);
            Assert.StartsWith(expectedHeader + "\n", help.Replace("\r\n", "\n"));
            Assert.Contains("/help", help);
            Assert.Contains("/exit", help);
        }
    }

    [Theory]
    [InlineData(ChatLanguages.Ukrainian, "NOMAD CHAT — локальна LLM: ", "без LLM")]
    [InlineData(ChatLanguages.Russian, "NOMAD CHAT — локальная LLM: ", "без LLM")]
    [InlineData(ChatLanguages.English, "NOMAD CHAT — local LLM: ", "no LLM")]
    public void Help_WithLlmConfigured_ShowsActualStatusInsteadOfBaseMode(string lang, string expectedPrefix, string absent)
    {
        foreach (var status in new[] { "READY", "LOADED" })
        {
            var help = ChatTexts.Help(lang, status);
            Assert.StartsWith(expectedPrefix + status + "\n", help.Replace("\r\n", "\n"));
            Assert.DoesNotContain(absent, help);
            Assert.Contains("/help", help);
        }
    }
}
