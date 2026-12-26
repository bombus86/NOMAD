namespace Nomad.Chat.Web.Browser;

public sealed record BrowserCommand(string Action, Guid? SessionId = null, Guid? TabId = null,
    string? Url = null, int? Index = null, bool AllowNetwork = false);

public static class BrowserCommands
{
    public static async Task<object> ExecuteAsync(BrowserEngine engine, BrowserCommand command, CancellationToken token = default)
    {
        Guid Session() => command.SessionId ?? throw new ArgumentException("SessionId required.");
        Guid Tab() => command.TabId ?? throw new ArgumentException("TabId required.");
        switch (command.Action?.Trim().ToLowerInvariant())
        {
            case "status": return new { capabilities = engine.Capabilities, sessions = engine.ListSessions() };
            case "create-session": return engine.CreateSession(new(command.AllowNetwork));
            case "get-session": return engine.GetSession(Session());
            case "close-session": return new { closed = engine.CloseSession(Session()) };
            case "close-all": engine.CloseAllSessions(); return new { closed = true };
            case "open-tab": return engine.OpenTab(Session());
            case "close-tab": return new { closed = engine.CloseTab(Session(), Tab()) };
            case "tabs": return engine.ListTabs(Session());
            case "active-tab": return engine.GetActiveTab(Session()) is { } tab ? tab : new { empty = true };
            case "set-active": engine.SetActiveTab(Session(), Tab()); return engine.GetSession(Session());
            case "navigate": return await engine.Navigate(Session(), Tab(), command.Url ?? "", token);
            case "follow": return await engine.Follow(Session(), Tab(), command.Index ?? 0, token);
            case "back": return engine.GoBack(Session(), Tab());
            case "forward": return engine.GoForward(Session(), Tab());
            case "reload": return await engine.Reload(Session(), Tab(), token);
            case "stop": engine.Stop(Session(), Tab()); return new { stopped = true };
            case "cookies": return engine.GetCookies(Session());
            case "clear-cookies": engine.ClearCookies(Session()); return new { cleared = true };
            case "clear-session-data": engine.ClearSessionData(Session()); return new { cleared = true };
            case "element": return await engine.ActivateElement(Session(), Tab(), command.Index ?? 0, token);
            case "content": return engine.GoCurrent(Session(), Tab());
            case "javascript": return new BrowserResult("UNSUPPORTED_CAPABILITY");
            default: throw new ArgumentException("Unknown browser action.");
        }
    }
}
