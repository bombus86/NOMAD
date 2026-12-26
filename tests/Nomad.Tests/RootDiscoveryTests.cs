using Nomad.Core;
using Nomad.Core.Errors;

namespace Nomad.Tests;

public sealed class RootDiscoveryTests
{
    [Fact]
    public void FindRootFrom_AncestorWithMarker_ReturnsRoot_IndependentOfCwd()
    {
        using var ws = new TestWorkspace("root");
        var deep = Path.Combine(ws.Root, "src", "Nomad.Cli", "bin", "Debug", "net10.0");
        Directory.CreateDirectory(deep);

        var found = NomadPaths.FindRootFrom(deep);

        Assert.NotNull(found);
        Assert.Equal(NomadPaths.NormalizeDirectory(ws.Root), found);
    }

    [Fact]
    public void Discover_ExplicitRoot_WithSpacesAndUnicode_IsSupported()
    {
        using var ws = new TestWorkspace("NOMAD тест 2.1");
        var paths = NomadPaths.Discover(ws.Root);

        Assert.Equal(RootSource.Explicit, paths.Source);
        Assert.Equal(NomadPaths.NormalizeDirectory(ws.Root), paths.Root);
        Assert.Equal(Path.Combine(paths.Root, "data"), paths.DataDir);
        Assert.Equal(Path.Combine(paths.Root, "data", "nomad.db"), paths.DatabasePath);
    }

    [Fact]
    public void Resolve_RelativePath_IsAnchoredAtRoot_NotCurrentDirectory()
    {
        using var ws = new TestWorkspace("anchor");
        var paths = NomadPaths.Discover(ws.Root);

        var resolved = paths.Resolve("data/logs/test.log");

        Assert.StartsWith(paths.Root, resolved, StringComparison.OrdinalIgnoreCase);
        Assert.True(paths.IsWithinRoot(resolved));
    }

    [Fact]
    public void Discover_MissingExplicitRoot_ThrowsRootInvalid()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nomad-missing-" + Guid.NewGuid().ToString("N"));
        var ex = Assert.Throws<NomadException>(() => NomadPaths.Discover(missing));
        Assert.Equal(NomadErrorCodes.RootInvalid, ex.Error.Code);
    }
}
