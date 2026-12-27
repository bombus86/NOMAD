using Nomad.Chat.Gpu;

namespace Nomad.Tests;

/// <summary>GPU-06: правила вибору AUTO лише з актуального профілю benchmark і виміряної вигоди.</summary>
public sealed class GpuSchedulerTests
{
    private static GpuBenchmarkProfile Profile(string mode = GpuModes.CpuGpu, double cpu = 10, double gpu = 12,
        string status = GpuBenchmarkStatuses.Pass, string quantization = "Q4_K_M") => new()
    {
        Key = "profile-key-1234567890", ModelFile = "models/tiny.gguf", Quantization = quantization,
        ContextSize = 512, RecommendedMode = mode, RecommendationReason = "measured",
        CpuGenerationTokensPerSecond = cpu, CpuGpuGenerationTokensPerSecond = gpu, CpuGpuStatus = status
    };

    private static GpuSchedulerInput Input(GpuBenchmarkProfile? profile = null, bool stale = false,
        double threshold = 5, string model = "models/tiny.gguf", string quantization = "Q4_K_M") => new()
    {
        RequestedMode = GpuModes.Auto, Enabled = true, ModelKey = model, Quantization = quantization,
        ContextSize = 512, MinGainPercent = threshold,
        Profiles = profile is null ? Array.Empty<GpuSchedulerProfileInfo>() : new[]
        {
            new GpuSchedulerProfileInfo { Profile = profile, Stale = stale, ChangedComponents = stale ? new[] { "driver" } : Array.Empty<string>() }
        }
    };

    [Fact]
    public void Decide_UsesCpuWhenEngineDisabledOrProfileMissing()
    {
        Assert.Equal(GpuSchedulerCodes.Disabled, GpuScheduler.Decide(Input(Profile()) with { Enabled = false }).ReasonCode);
        Assert.Equal(GpuSchedulerCodes.NoProfile, GpuScheduler.Decide(Input()).ReasonCode);
    }

    [Fact]
    public void Decide_UsesCpuForStaleOrDifferentModelOrQuantization()
    {
        Assert.Equal(GpuSchedulerCodes.ProfileStale, GpuScheduler.Decide(Input(Profile(), stale: true)).ReasonCode);
        Assert.Equal(GpuSchedulerCodes.ModelMismatch, GpuScheduler.Decide(Input(Profile(), model: "models/other.gguf")).ReasonCode);
        Assert.Equal(GpuSchedulerCodes.ModelMismatch, GpuScheduler.Decide(Input(Profile(), quantization: "Q8_0")).ReasonCode);
    }

    [Fact]
    public void Decide_RequiresMeasuredStableGainAboveConfiguredThreshold()
    {
        var good = GpuScheduler.Decide(Input(Profile(cpu: 10, gpu: 12), threshold: 5));
        Assert.Equal(GpuModes.CpuGpu, good.SelectedMode);
        Assert.InRange(good.GainPercent!.Value, 19.999, 20.001);

        var below = GpuScheduler.Decide(Input(Profile(cpu: 10, gpu: 10.4), threshold: 5));
        Assert.Equal(GpuModes.Cpu, below.SelectedMode);
        Assert.Equal(GpuSchedulerCodes.GainBelowThreshold, below.ReasonCode);

        var incomplete = GpuScheduler.Decide(Input(Profile(status: GpuBenchmarkStatuses.Skipped)));
        Assert.Equal(GpuModes.Cpu, incomplete.SelectedMode);
        Assert.Equal(GpuSchedulerCodes.ProfileIncomplete, incomplete.ReasonCode);
    }

    [Fact]
    public void Decide_PreservesExplicitModeWithoutAdaptiveSelection()
    {
        var decision = GpuScheduler.Decide(Input(Profile()) with { RequestedMode = GpuModes.Gpu });
        Assert.Equal(GpuModes.Gpu, decision.SelectedMode);
        Assert.False(decision.Adaptive);
        Assert.Equal(GpuSchedulerCodes.Explicit, decision.ReasonCode);
    }
}
