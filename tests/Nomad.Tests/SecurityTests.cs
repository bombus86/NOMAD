using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Security;

namespace Nomad.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void SecretRedactor_RedactsCredentials_AndKeepsPlainText()
    {
        var redactor = new SecretRedactor();
        var text = "authToken=abc1234567890 password: hunter2 Bearer abcdefghijklmnop sk-1234567890abcdef " +
                   "hex=0123456789abcdef0123456789abcdef01234567 звичайний текст";

        var result = redactor.Redact(text);

        Assert.DoesNotContain("abc1234567890", result);
        Assert.DoesNotContain("hunter2", result);
        Assert.DoesNotContain("abcdefghijklmnop", result);
        Assert.DoesNotContain("sk-1234567890abcdef", result);
        Assert.DoesNotContain("0123456789abcdef0123456789abcdef01234567", result);
        Assert.Contains("звичайний текст", result);
        Assert.Contains("***", result);

        var authHeader = redactor.Redact("Authorization: Bearer abcdef1234567890 інше");
        Assert.DoesNotContain("abcdef1234567890", authHeader);
        Assert.Contains("інше", authHeader);
        Assert.Contains("***", authHeader);
    }

    [Fact]
    public void PathGuard_AllowsInsideData_AndDeniesTraversalOrOutsideRoot()
    {
        using var ws = new TestWorkspace("guard");
        ws.WriteBaseConfig();
        var paths = NomadPaths.Discover(ws.Root);
        var config = NomadConfigLoader.Load(paths).Config;
        var guard = new PathGuard(paths, config);

        var inside = guard.ResolveAllowed("data/logs/test.log");
        Assert.True(paths.IsWithinRoot(inside));
        Assert.StartsWith(paths.DataDir, inside, StringComparison.OrdinalIgnoreCase);

        var traversal = Assert.Throws<NomadException>(() => guard.ResolveAllowed("../outside.txt"));
        Assert.Equal(NomadErrorCodes.SecurityPathDenied, traversal.Error.Code);

        var absoluteOutside = Path.Combine(Path.GetTempPath(), "nomad-evil.txt");
        var outside = Assert.Throws<NomadException>(() => guard.ResolveAllowed(absoluteOutside));
        Assert.Equal(NomadErrorCodes.SecurityPathDenied, outside.Error.Code);
    }

    [Fact]
    public void PathGuard_SanitizeFileName_StripsTraversalAndInvalidChars()
    {
        var sanitized = PathGuard.SanitizeFileName("..\\..\\evil:name?.txt");

        Assert.DoesNotContain("..", sanitized);
        Assert.DoesNotContain(":", sanitized);
        Assert.DoesNotContain("?", sanitized);
        Assert.False(string.IsNullOrWhiteSpace(sanitized));
    }

    [Fact]
    public void PathGuard_ResolveNewFile_StaysInsideAllowedDirectory()
    {
        using var ws = new TestWorkspace("guard2");
        ws.WriteBaseConfig();
        var paths = NomadPaths.Discover(ws.Root);
        var config = NomadConfigLoader.Load(paths).Config;
        var guard = new PathGuard(paths, config);

        var file = guard.ResolveNewFile("data", "notes.txt");

        Assert.StartsWith(Path.Combine(paths.Root, "data"), file, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("notes.txt", Path.GetFileName(file));
    }
}
