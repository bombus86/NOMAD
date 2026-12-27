using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;

namespace Nomad.Tests;

public sealed class ConfigTests
{
    [Fact]
    public void Load_CreatesLocalOverlay_WithRandomToken_AndKeepsBaseUnchanged()
    {
        using var ws = new TestWorkspace("cfg");
        var basePath = ws.WriteBaseConfig();
        var before = File.ReadAllText(basePath);
        var paths = NomadPaths.Discover(ws.Root);

        var result = NomadConfigLoader.Load(paths);

        Assert.True(result.LocalConfigCreated);
        Assert.True(File.Exists(result.LocalConfigPath));
        var local = File.ReadAllText(result.LocalConfigPath);
        Assert.Contains("\"authToken\"", local);
        Assert.Contains("\"authToken\": \"\"", File.ReadAllText(basePath));
        Assert.Equal(before, File.ReadAllText(basePath));

        var token = result.Config.Api.AuthToken;
        Assert.Equal(48, token.Length);
        Assert.All(token, ch => Assert.True(Uri.IsHexDigit(ch)));
        Assert.True(paths.IsWithinRoot(result.LocalConfigPath));
    }

    [Fact]
    public void Load_SecondTime_ReusesExistingOverlay()
    {
        using var ws = new TestWorkspace("cfg2");
        ws.WriteBaseConfig();
        var paths = NomadPaths.Discover(ws.Root);
        var first = NomadConfigLoader.Load(paths);

        var second = NomadConfigLoader.Load(paths);

        Assert.False(second.LocalConfigCreated);
        Assert.True(second.LocalConfigPresent);
        Assert.Equal(first.Config.Api.AuthToken, second.Config.Api.AuthToken);
    }

    [Fact]
    public void Load_LocalOverlay_OverridesBaseValues()
    {
        using var ws = new TestWorkspace("cfg3");
        ws.WriteBaseConfig(port: 8420);
        ws.WriteLocalConfig("{ \"api\": { \"port\": 8555 } }");
        var paths = NomadPaths.Discover(ws.Root);

        var result = NomadConfigLoader.Load(paths);

        Assert.False(result.LocalConfigCreated);
        Assert.Equal(8555, result.Config.Api.Port);
    }

    [Theory]
    [InlineData(80, false)]
    [InlineData(8420, true)]
    public void Load_InvalidApiSettings_ThrowsValidationFailed(int port, bool allowLan)
    {
        using var ws = new TestWorkspace("cfgbad");
        ws.WriteBaseConfig(port: port, allowLan: allowLan);
        var paths = NomadPaths.Discover(ws.Root);

        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(paths));
        Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(100, true)]
    [InlineData(-0.1, false)]
    [InlineData(100.1, false)]
    public void Load_GpuAutoMinGainPercent_ValidatesRange(double value, bool valid)
    {
        using var ws = new TestWorkspace("cfg-gpu06-threshold");
        ws.WriteBaseConfig();
        ws.WriteLocalConfig("{ \"gpuEngine\": { \"autoMinGainPercent\": " +
                            value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " } }");
        var paths = NomadPaths.Discover(ws.Root);

        if (valid)
            Assert.Equal(value, NomadConfigLoader.Load(paths).Config.GpuEngine.AutoMinGainPercent);
        else
        {
            var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(paths));
            Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
        }
    }

    [Fact]
    public void Load_InvalidJson_ThrowsInvalidJson()
    {
        using var ws = new TestWorkspace("cfgjson");
        File.WriteAllText(Path.Combine(ws.Root, "config", "nomad.json"), "{ not valid json");
        var paths = NomadPaths.Discover(ws.Root);

        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(paths));
        Assert.Equal(NomadErrorCodes.ConfigInvalidJson, ex.Error.Code);
    }

    [Fact]
    public void Load_MissingBaseConfig_ThrowsConfigNotFound()
    {
        using var ws = new TestWorkspace("cfgmissing");
        var paths = NomadPaths.Discover(ws.Root);

        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(paths));
        Assert.Equal(NomadErrorCodes.ConfigNotFound, ex.Error.Code);
    }
}
