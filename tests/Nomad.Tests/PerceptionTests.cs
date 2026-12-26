using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Chat.Tools;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;

namespace Nomad.Tests;

/// <summary>
/// ADVANCED-01E, доповнення «Perception, Audio, Video &amp; Computer Vision Readiness»:
/// розширювані категорії, каталог можливостей, провайдери, контракти даних/подій, окремі чутливі дозволи.
/// Тестові провайдери реєструються лише в ізольованих тестових застосунках і не потрапляють у production.
/// </summary>
public sealed class PerceptionTests
{
    private sealed class FakeTool : ITool
    {
        public ToolDescriptor Descriptor { get; init; } = new()
        {
            ToolId = "test.echo",
            Name = "Test echo",
            Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead },
            RiskLevel = ToolRiskLevels.A,
            Permission = PermissionScopes.None,
            TimeoutMs = 2000
        };
        public bool Available { get; init; } = true;
        public bool IsAvailable => Available;
        public Func<ToolRequest, ToolExecutionContext, CancellationToken, Task<ToolExecutionOutcome>>? Handler { get; init; }
        public int Calls { get; private set; }

        public Task<ToolExecutionOutcome> ExecuteAsync(ToolRequest request, ToolExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Handler is not null
                ? Handler(request, context, cancellationToken)
                : Task.FromResult(ToolExecutionOutcome.Ok(new JsonObject { ["echo"] = request.ToolId }, "ok"));
        }
    }

    private sealed class TestProvider : IToolProvider
    {
        public ToolProviderDescriptor Descriptor { get; init; } = new()
        {
            ProviderId = "test.provider",
            DisplayName = "Test Provider",
            Version = "0.1.0",
            Status = ToolProviderStatuses.Available,
            Capabilities = Array.Empty<string>(),
            IsBuiltIn = false
        };
        public bool Available { get; set; } = true;
        public bool IsAvailable => Available;
        public IReadOnlyList<ITool> Tools { get; init; } = Array.Empty<ITool>();
        public IReadOnlyList<ITool> GetTools() => Tools;
    }

    private static NomadApplication NewApp(TestWorkspace ws)
    {
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        return NomadApplication.Create(ws.Root, applyCpuLimit: false);
    }

    private static ToolRequestInput Input(string toolId, JsonObject? parameters = null) =>
        new() { ToolId = toolId, Parameters = parameters, Source = ToolRequestSources.Api, UserContext = "test" };

    // ==================== 1. реєстр провайдерів ====================

    [Fact]
    public void ProviderRegistry_BuiltIn_AlwaysPresent_AndValidatesRegistration()
    {
        var registry = new ToolProviderRegistry();
        Assert.Equal(1, registry.Count);
        Assert.True(registry.Exists(ToolProviders.BuiltIn));
        Assert.True(registry.IsProviderAvailable(ToolProviders.BuiltIn));
        Assert.False(registry.IsProviderAvailable("test.missing"));
        var builtIn = registry.List().Single();
        Assert.True(builtIn.IsBuiltIn);
        Assert.Equal(ToolProviderStatuses.Available, builtIn.Status);
        Assert.Contains(ToolCapabilities.FilesystemWrite, builtIn.Capabilities);

        var provider = new TestProvider { Descriptor = new() { ProviderId = "test.alpha", DisplayName = "Alpha", Version = "1.0", Status = ToolProviderStatuses.Available } };
        registry.Register(provider);
        Assert.Equal(2, registry.Count);
        Assert.True(registry.IsProviderAvailable("test.alpha"));
        Assert.Equal("test.alpha", registry.Get("test.alpha")!.Descriptor.ProviderId);

        // Повторна реєстрація, зарезервований ID, порожній ID, невідомий статус — відхиляються.
        var dup = Assert.Throws<NomadException>(() => registry.Register(provider));
        Assert.Equal(NomadErrorCodes.ToolDuplicate, dup.Error.Code);
        var reserved = Assert.Throws<NomadException>(() => registry.Register(new TestProvider
        {
            Descriptor = new() { ProviderId = ToolProviders.BuiltIn, Status = ToolProviderStatuses.Available }
        }));
        Assert.Equal(NomadErrorCodes.ToolDuplicate, reserved.Error.Code);
        var empty = Assert.Throws<NomadException>(() => registry.Register(new TestProvider
        {
            Descriptor = new() { ProviderId = "  ", Status = ToolProviderStatuses.Available }
        }));
        Assert.Equal(NomadErrorCodes.ToolValidationFailed, empty.Error.Code);
        var badStatus = Assert.Throws<NomadException>(() => registry.Register(new TestProvider
        {
            Descriptor = new() { ProviderId = "test.bad", Status = "READY" }
        }));
        Assert.Equal(NomadErrorCodes.ToolValidationFailed, badStatus.Error.Code);

        // Провайдер зі статусом AVAILABLE, але IsAvailable=false → у списку UNAVAILABLE, не доступний.
        var notReady = new TestProvider { Available = false, Descriptor = new() { ProviderId = "test.notready", DisplayName = "NR", Status = ToolProviderStatuses.Available } };
        registry.Register(notReady);
        var listed = registry.List().First(p => p.ProviderId == "test.notready");
        Assert.Equal(ToolProviderStatuses.Unavailable, listed.Status);
        Assert.False(registry.IsProviderAvailable("test.notready"));

        // Провайдер, який кидає виняток у IsAvailable, не валить реєстр.
        registry.Register(new ThrowingProvider());
        Assert.False(registry.IsProviderAvailable("test.throws"));
        Assert.Equal(ToolProviderStatuses.Unavailable, registry.List().First(p => p.ProviderId == "test.throws").Status);
    }

    private sealed class ThrowingProvider : IToolProvider
    {
        public ToolProviderDescriptor Descriptor { get; } = new()
        {
            ProviderId = "test.throws", DisplayName = "Throws", Status = ToolProviderStatuses.Available
        };
        public bool IsAvailable => throw new InvalidOperationException("probe failed");
        public IReadOnlyList<ITool> GetTools() => Array.Empty<ITool>();
    }

    // ==================== 2. реєстрація тестового провайдера в ізольованому застосунку ====================

    [Fact]
    public async Task TestProvider_Registration_AddsTools_ButTheyObeySamePolicyApprovalAndAudit()
    {
        using var ws = new TestWorkspace("pc-provider");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        // До реєстрації: лише вбудований провайдер, тестових інструментів немає.
        Assert.Single(broker.ListProviders());
        // ADVANCED-01F: 32 вбудованих (11 з 01E + 14 файлових + 7 архівних).
        Assert.Equal(37, broker.Registry.Count);
        Assert.False(broker.Registry.Exists("test.provider.echo"));

        var echo = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.provider.echo", Name = "Provider echo", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A,
                Permission = PermissionScopes.None, ProviderId = "test.provider", ProviderVersion = "0.1.0"
            }
        };
        var listen = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.provider.listen", Name = "Provider listen", Category = ToolCategories.Audio,
                Capabilities = new[] { "audio.capture" }, RiskLevel = ToolRiskLevels.A,
                Permission = PermissionScopes.None, ProviderId = "test.provider",
                SensitiveResources = new[] { ToolSensitiveResources.Microphone },
                InputDataTypes = new[] { ToolDataTypes.AudioStream }, OutputDataTypes = new[] { ToolDataTypes.Json }
            }
        };
        var write = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.provider.write", Name = "Provider write", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.B,
                Permission = PermissionScopes.UserConfirmation, RequiresApproval = true, ProviderId = "test.provider"
            }
        };
        var provider = new TestProvider
        {
            Descriptor = new()
            {
                ProviderId = "test.provider", DisplayName = "Test Provider", Version = "0.1.0",
                Kind = "test-double", Status = ToolProviderStatuses.Available,
                Capabilities = new[] { "audio.capture", "speech.recognize" },
                SupportedFormats = new[] { "wav", "pcm" },
                ExecutionModes = new[] { ToolExecutionModes.OneShot, ToolExecutionModes.Streaming },
                SensitiveResources = new[] { ToolSensitiveResources.Microphone }
            },
            Tools = new ITool[] { echo, listen, write }
        };

        broker.RegisterProvider(provider);

        // Провайдер і його інструменти зареєстровані; подія в журналі.
        Assert.Equal(2, broker.ListProviders().Count);
        var listed = broker.ListProviders().First(p => p.ProviderId == "test.provider");
        Assert.Equal(ToolProviderStatuses.Available, listed.Status);
        Assert.False(listed.IsBuiltIn);
        Assert.Equal(40, broker.Registry.Count); // 37 вбудованих + 3 інструменти тестового провайдера
        Assert.Equal(2, broker.GetStatus().ProvidersRegistered);
        Assert.Contains(broker.GetHistory(), e => e.Event == ToolEvents.ProviderRegistered && e.Details.Contains("test.provider"));

        // Дозволений інструмент провайдера виконується через той самий pipeline і журналюється.
        var rEcho = await broker.ExecuteAsync(Input("test.provider.echo"));
        Assert.Equal(ToolExecutionStatuses.Succeeded, rEcho.Status);
        Assert.True(rEcho.Success);
        Assert.Equal(1, echo.Calls);
        Assert.Equal("test.provider.echo", rEcho.Data!["echo"]!.GetValue<string>());
        Assert.Contains(broker.GetHistory(toolId: "test.provider.echo"), e => e.Event == ToolEvents.ExecutionSucceeded);

        // Інструмент сприйняття (аудіо/мікрофон) зареєстровано, але політика блокує його: BLOCKED + DENIED.
        Assert.Equal(ToolAvailability.Blocked, broker.Registry.GetAvailability("test.provider.listen"));
        var rListen = await broker.ExecuteAsync(Input("test.provider.listen"));
        Assert.Equal(ToolExecutionStatuses.Denied, rListen.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, rListen.ErrorCode);
        Assert.False(rListen.Success);
        Assert.Equal(0, listen.Calls);

        // Рівень B провайдера теж потребує підтвердження (той самий механізм, що й для вбудованих).
        var rWrite = await broker.ExecuteAsync(Input("test.provider.write"));
        Assert.Equal(ToolExecutionStatuses.WaitingApproval, rWrite.Status);
        Assert.Equal(0, write.Calls);
        Assert.NotNull(rWrite.Approval);
        Assert.Equal("test.provider.write", rWrite.Approval!.ToolId);
        var approved = await broker.ApproveAsync(rWrite.RequestId, "тест провайдера");
        Assert.True(approved.Success);
        Assert.Equal(1, write.Calls);

        // Статус можливостей після реєстрації провайдера:
        // audio.capture — інструмент є, політика забороняє → BLOCKED (не AVAILABLE);
        // speech.recognize — провайдер оголошує й він доступний, але інструмента немає → PROVIDER_INSTALLED.
        var caps = broker.GetCapabilities().ToDictionary(c => c.Capability, StringComparer.OrdinalIgnoreCase);
        var audio = caps["audio.capture"];
        Assert.Equal(ToolCapabilityStatuses.Blocked, audio.Status);
        Assert.True(audio.Blocked);
        Assert.False(audio.Available);
        Assert.False(audio.Active);
        Assert.Contains("test.provider.listen", audio.Tools);
        Assert.Contains("test.provider", audio.Providers);

        var speech = caps["speech.recognize"];
        Assert.Equal(ToolCapabilityStatuses.ProviderInstalled, speech.Status);
        Assert.True(speech.ProviderInstalled);
        Assert.False(speech.Available);
        Assert.Empty(speech.Tools);

        // Решта запланованих можливостей залишається PLANNED.
        Assert.Equal(ToolCapabilityStatuses.Planned, caps["camera.capture"].Status);
        Assert.False(caps["camera.capture"].Available);

        // Невідповідний ProviderId або дубль ToolId → реєстрація відхиляється атомарно.
        var wrongProvider = new TestProvider
        {
            Descriptor = new() { ProviderId = "test.atomic", DisplayName = "Atomic", Status = ToolProviderStatuses.Available },
            Tools = new ITool[]
            {
                new FakeTool { Descriptor = new() { ToolId = "test.atomic.good", Name = "Good", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead }, ProviderId = "test.atomic" } },
                new FakeTool { Descriptor = new() { ToolId = "test.atomic.bad", Name = "Bad", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead }, ProviderId = "nomad.builtin" } }
            }
        };
        var ex = Assert.Throws<NomadException>(() => broker.RegisterProvider(wrongProvider));
        Assert.Equal(NomadErrorCodes.ToolValidationFailed, ex.Error.Code);
        Assert.False(broker.Providers.Exists("test.atomic"));
        Assert.False(broker.Registry.Exists("test.atomic.good"));
        Assert.Equal(40, broker.Registry.Count); // 37 вбудованих + 3 інструменти тестового провайдера

        var duplicateTool = new TestProvider
        {
            Descriptor = new() { ProviderId = "test.dup", DisplayName = "Dup", Status = ToolProviderStatuses.Available },
            Tools = new ITool[]
            {
                new FakeTool { Descriptor = new() { ToolId = "test.provider.echo", Name = "Dup", Category = ToolCategories.Utility, Capabilities = new[] { ToolCapabilities.ToolsRead }, ProviderId = "test.dup" } }
            }
        };
        var dup = Assert.Throws<NomadException>(() => broker.RegisterProvider(duplicateTool));
        Assert.Equal(NomadErrorCodes.ToolDuplicate, dup.Error.Code);
        Assert.False(broker.Providers.Exists("test.dup"));

        var duplicateProvider = Assert.Throws<NomadException>(() => broker.RegisterProvider(new TestProvider
        {
            Descriptor = new() { ProviderId = "test.provider", DisplayName = "Again", Status = ToolProviderStatuses.Available }
        }));
        Assert.Equal(NomadErrorCodes.ToolDuplicate, duplicateProvider.Error.Code);
    }

    [Fact]
    public async Task UnavailableProvider_OrTool_DeniesExecution_AndBecomesAvailableWhenReady()
    {
        using var ws = new TestWorkspace("pc-unavail");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        var tool = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.ml.run", Name = "ML run", Category = ToolCategories.Utility,
                Capabilities = new[] { "ml.inference" }, RiskLevel = ToolRiskLevels.A, Permission = PermissionScopes.None,
                ProviderId = "test.ml.provider", RequiredModels = new[] { "test-model.onnx" }, EstimatedRamMb = 512
            }
        };
        var provider = new TestProvider
        {
            Available = false,
            Descriptor = new()
            {
                ProviderId = "test.ml.provider", DisplayName = "Test ML Provider", Version = "0.1.0",
                Status = ToolProviderStatuses.Available, Capabilities = new[] { "ml.inference" },
                ExternalDependencies = new[] { "onnxruntime" }
            },
            Tools = new ITool[] { tool }
        };
        broker.RegisterProvider(provider);

        // Провайдер оголошений, але рушій не встановлено/недоступний → інструмент UNAVAILABLE.
        Assert.False(broker.Providers.IsProviderAvailable("test.ml.provider"));
        Assert.Equal(ToolProviderStatuses.Unavailable, broker.ListProviders().First(p => p.ProviderId == "test.ml.provider").Status);
        Assert.Equal(ToolAvailability.Unavailable, broker.Registry.GetAvailability("test.ml.run"));
        var denied = await broker.ExecuteAsync(Input("test.ml.run"));
        Assert.False(denied.Success);
        Assert.Equal(ToolExecutionStatuses.Failed, denied.Status);
        Assert.Equal(ToolErrorCodes.ToolUnavailable, denied.ErrorCode);
        Assert.Equal(0, tool.Calls);
        Assert.Contains(broker.GetHistory(toolId: "test.ml.run"), e => e.Event == ToolEvents.RequestCreated);

        // Можливість не стає PROVIDER_INSTALLED/AVAILABLE, поки провайдер недоступний.
        var cap = broker.GetCapabilities().First(c => c.Capability == "ml.inference");
        Assert.NotEqual(ToolCapabilityStatuses.ProviderInstalled, cap.Status);
        Assert.NotEqual(ToolCapabilityStatuses.Available, cap.Status);
        Assert.False(cap.Available);

        // Провайдер став доступним (без перезапуску) → інструмент доступний; але політика сприйняття
        // (namespace ml) усе одно блокує виконання на етапі ADVANCED-01E, навіть якщо провайдер готовий.
        provider.Available = true;
        Assert.Equal(ToolProviderStatuses.Available, broker.ListProviders().First(p => p.ProviderId == "test.ml.provider").Status);
        // Категорія Utility, але capability ml.inference → політика забороняє perception-capability → BLOCKED.
        Assert.Equal(ToolAvailability.Blocked, broker.Registry.GetAvailability("test.ml.run"));
        var blocked = await broker.ExecuteAsync(Input("test.ml.run"));
        Assert.Equal(ToolExecutionStatuses.Denied, blocked.Status);
        Assert.Equal(ToolErrorCodes.PermissionDenied, blocked.ErrorCode);
        Assert.Equal(0, tool.Calls);
        var cap2 = broker.GetCapabilities().First(c => c.Capability == "ml.inference");
        Assert.Equal(ToolCapabilityStatuses.Blocked, cap2.Status);
        Assert.False(cap2.Available);

        // Провайдер, який не має жодного інструмента, але оголошує можливість і доступний → PROVIDER_INSTALLED.
        broker.RegisterProvider(new TestProvider
        {
            Descriptor = new()
            {
                ProviderId = "test.vision.provider", DisplayName = "Vision (planned)", Status = ToolProviderStatuses.Available,
                Capabilities = new[] { "vision.ocr" }
            }
        });
        var ocr = broker.GetCapabilities().First(c => c.Capability == "vision.ocr");
        Assert.Equal(ToolCapabilityStatuses.ProviderInstalled, ocr.Status);
        Assert.False(ocr.Available);

        // Провайдер зі статусом NOT_INSTALLED не робить можливість встановленою.
        broker.RegisterProvider(new TestProvider
        {
            Descriptor = new()
            {
                ProviderId = "test.speech.provider", DisplayName = "Speech (not installed)", Status = ToolProviderStatuses.NotInstalled,
                Capabilities = new[] { "speech.synthesize" }
            }
        });
        var tts = broker.GetCapabilities().First(c => c.Capability == "speech.synthesize");
        Assert.NotEqual(ToolCapabilityStatuses.ProviderInstalled, tts.Status);
        Assert.False(tts.Available);
        Assert.False(tts.Blocked);
    }

    // ==================== 3. окремі чутливі дозволи та політика ====================

    [Fact]
    public void SensitivePermissions_AreSeparate_AndPolicyDeniesThemWithoutChangingGlobalFlags()
    {
        using var ws = new TestWorkspace("pc-perm");
        using var app = NewApp(ws);
        var config = app.Config;
        var policy = new ToolPermissionPolicy(config);

        // Кожен чутливий ресурс має власний окремий дозвіл; дозволи різні.
        var permissions = ToolSensitiveResources.All.Select(ToolSensitiveResources.PermissionFor).ToList();
        Assert.Equal(ToolSensitiveResources.All.Length, permissions.Distinct(StringComparer.Ordinal).Count());
        Assert.All(permissions, p => Assert.False(string.IsNullOrWhiteSpace(p)));
        Assert.Equal("microphone.access", ToolSensitiveResources.PermissionFor(ToolSensitiveResources.Microphone));
        Assert.Equal("camera.access", ToolSensitiveResources.PermissionFor(ToolSensitiveResources.Camera));
        Assert.Equal("face.recognize", ToolSensitiveResources.PermissionFor(ToolSensitiveResources.FaceRecognition));
        Assert.Equal("external.transfer", ToolSensitiveResources.PermissionFor(ToolSensitiveResources.ExternalTransfer));
        Assert.All(permissions, p => Assert.NotEqual(PermissionScopes.None, p));
        Assert.Equal(2, ToolSensitiveResources.PermissionsFor(new[] { ToolSensitiveResources.Microphone, ToolSensitiveResources.AudioStorage }).Count);
        Assert.Empty(ToolSensitiveResources.PermissionsFor(null));

        // Кожен окремий ресурс у описі інструмента → DENY з окремим дозволом (навіть для рівня B і категорії Utility).
        foreach (var resource in ToolSensitiveResources.All)
        {
            foreach (var risk in new[] { ToolRiskLevels.A, ToolRiskLevels.B })
            {
                var d = new ToolDescriptor
                {
                    ToolId = "test.sensitive." + resource, Name = "Sensitive", Category = ToolCategories.Utility,
                    Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = risk,
                    Permission = risk == ToolRiskLevels.B ? PermissionScopes.UserConfirmation : PermissionScopes.None,
                    SensitiveResources = new[] { resource }
                };
                var decision = policy.Evaluate(d, new ToolRequest { ToolId = d.ToolId });
                Assert.False(decision.Allowed, $"{resource}/{risk} має бути заборонено");
                Assert.Equal(ToolPermissionDecisions.Deny, decision.Decision);
                Assert.Equal(PermissionScopes.SeparatePermission, decision.RequiredPermission);
                Assert.Equal(ToolErrorCodes.PermissionDenied, decision.ReasonCode);
                Assert.Contains(resource, decision.Message);
            }
        }

        // RequiredPermissions із чутливим ресурсом або RequiresPhysicalDevice — теж DENY.
        var byPermission = new ToolDescriptor
        {
            ToolId = "test.byperm", Name = "By permission", Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A,
            RequiredPermissions = new[] { ToolSensitiveResources.Camera }
        };
        Assert.False(policy.Evaluate(byPermission, new ToolRequest { ToolId = byPermission.ToolId }).Allowed);
        var physical = new ToolDescriptor
        {
            ToolId = "test.phys", Name = "Physical", Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A, RequiresPhysicalDevice = true
        };
        Assert.False(policy.Evaluate(physical, new ToolRequest { ToolId = physical.ToolId }).Allowed);

        // Кожна категорія сприйняття заборонена політикою (AllowPerception=false).
        foreach (var category in ToolCategories.PerceptionCategories)
        {
            var d = new ToolDescriptor
            {
                ToolId = "test.cat." + category, Name = "Perception category", Category = category,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A
            };
            var decision = policy.Evaluate(d, new ToolRequest { ToolId = d.ToolId });
            Assert.False(decision.Allowed, $"категорія {category} має бути заборонена");
            Assert.Equal(PermissionScopes.SeparatePermission, decision.RequiredPermission);
        }

        // Можливість із простору імен сприйняття заборонена навіть у дозволеній категорії Utility.
        foreach (var capability in new[] { "audio.capture", "speech.recognize", "camera.stream", "vision.face.recognize", "video.record", "perception.events.subscribe", "ml.inference" })
        {
            var d = new ToolDescriptor
            {
                ToolId = "test.cap", Name = "Perception capability", Category = ToolCategories.Utility,
                Capabilities = new[] { capability }, RiskLevel = ToolRiskLevels.A
            };
            var decision = policy.Evaluate(d, new ToolRequest { ToolId = d.ToolId });
            Assert.False(decision.Allowed, $"можливість {capability} має бути заборонена");
            Assert.Equal(ToolPermissionDecisions.Deny, decision.Decision);
        }

        // Не-ONESHOT режими (потоковий, сесійний, подієвий, пакетний) заборонені на етапі ADVANCED-01E.
        foreach (var mode in ToolExecutionModes.All)
        {
            var d = new ToolDescriptor
            {
                ToolId = "test.mode", Name = "Mode", Category = ToolCategories.Utility,
                Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A, ExecutionMode = mode
            };
            var decision = policy.Evaluate(d, new ToolRequest { ToolId = d.ToolId });
            if (mode == ToolExecutionModes.OneShot)
                Assert.True(decision.Allowed);
            else
                Assert.False(decision.Allowed, $"режим {mode} має бути заборонено");
        }

        // Невідомий режим виконання теж не виконується.
        var unknownMode = new ToolDescriptor
        {
            ToolId = "test.mode.bad", Name = "Bad mode", Category = ToolCategories.Utility,
            Capabilities = new[] { ToolCapabilities.ToolsRead }, RiskLevel = ToolRiskLevels.A, ExecutionMode = "BACKGROUND"
        };
        Assert.False(policy.Evaluate(unknownMode, new ToolRequest { ToolId = unknownMode.ToolId }).Allowed);

        // Конфігурація лишається безпечною: жоден чутливий/небезпечний прапорець не активний.
        Assert.False(config.ToolBroker.AllowPerception);
        Assert.False(config.ToolBroker.AllowShell);
        Assert.False(config.ToolBroker.AllowExternalExecutables);
        Assert.False(config.ToolBroker.AllowNetwork);
    }

    // ==================== 4. контракти даних, подій і можливостей ====================

    [Fact]
    public void Contracts_DataTypes_ExecutionModes_Events_AndResourceReferences_AreComplete()
    {
        // Типи даних (доповнення §7).
        foreach (var t in new[]
                 {
                     ToolDataTypes.Text, ToolDataTypes.Json, ToolDataTypes.StructuredData, ToolDataTypes.FileReference,
                     ToolDataTypes.AudioFile, ToolDataTypes.AudioStream, ToolDataTypes.Image, ToolDataTypes.ImageFrame,
                     ToolDataTypes.VideoFile, ToolDataTypes.VideoStream, ToolDataTypes.DeviceReference, ToolDataTypes.ModelReference,
                     ToolDataTypes.DetectionResult, ToolDataTypes.PerceptionEvent
                 })
            Assert.True(ToolDataTypes.IsKnown(t), $"тип {t} має бути відомий");
        Assert.Equal(14, ToolDataTypes.All.Length);
        Assert.False(ToolDataTypes.IsKnown("Hologram"));
        Assert.Equal(5, ToolExecutionModes.All.Length);
        Assert.True(ToolExecutionModes.IsKnown("oneshot"));
        Assert.False(ToolExecutionModes.IsKnown("FOREVER"));

        // Простори імен можливостей (доповнення §4).
        foreach (var ns in new[] { "audio", "speech", "camera", "vision", "video", "perception", "ml" })
        {
            Assert.True(ToolCapabilityNamespaces.IsPerceptionCapability(ns + ".test"));
            Assert.Contains(ToolCapabilityCatalog.All, c => c.Namespace == ns && c.Planned);
        }
        Assert.False(ToolCapabilityNamespaces.IsPerceptionCapability("system.read"));
        Assert.False(ToolCapabilityNamespaces.IsPerceptionCapability("filesystem.write"));
        Assert.False(ToolCapabilityNamespaces.IsPerceptionCapability("tools.read"));
        Assert.Equal("vision", ToolCapabilityNamespaces.NamespaceOf("vision.face.recognize"));
        Assert.True(ToolCapabilityCatalog.IsKnown("vision.face.recognize"));
        Assert.True(ToolCapabilityCatalog.IsKnown("tools.read"));
        Assert.False(ToolCapabilityCatalog.IsKnown("audio.teleport"));

        // Події сприйняття (доповнення §9): 15 типів, усі унікальні.
        Assert.Equal(15, ToolPerceptionEventTypes.All.Length);
        Assert.Equal(15, ToolPerceptionEventTypes.All.Distinct(StringComparer.Ordinal).Count());
        foreach (var e in new[]
                 {
                     ToolPerceptionEventTypes.SpeechDetected, ToolPerceptionEventTypes.SpeechRecognized,
                     ToolPerceptionEventTypes.VoiceCommandRecognized, ToolPerceptionEventTypes.SoundDetected,
                     ToolPerceptionEventTypes.MotionDetected, ToolPerceptionEventTypes.ObjectDetected,
                     ToolPerceptionEventTypes.ObjectTracked, ToolPerceptionEventTypes.FaceDetected,
                     ToolPerceptionEventTypes.FaceRecognized, ToolPerceptionEventTypes.GestureDetected,
                     ToolPerceptionEventTypes.CameraConnected, ToolPerceptionEventTypes.CameraDisconnected,
                     ToolPerceptionEventTypes.AudioDeviceConnected, ToolPerceptionEventTypes.AudioDeviceDisconnected,
                     ToolPerceptionEventTypes.VideoAnalysisCompleted
                 })
            Assert.Contains(e, ToolPerceptionEventTypes.All);

        // Структура події: лише метадані/посилання, без сирих медіаданих; RetentionSeconds=0 — не зберігати.
        var reference = new ToolResourceReference
        {
            ResourceId = "res-1", Kind = ToolDataTypes.AudioFile, MediaType = "audio/wav",
            RelativePath = "workspace/tools/sample.wav", SizeBytes = 1024, Sha256 = new string('a', 64)
        };
        var stream = new ToolStreamDescriptor
        {
            StreamId = "stream-1", DataType = ToolDataTypes.AudioStream, MediaType = "audio/pcm",
            SampleRateHz = 16000, Channels = 1, IsLive = true, SessionId = "sess-1"
        };
        var device = new ToolDeviceReference
        {
            DeviceId = "dev-1", Kind = "microphone", DisplayName = "Test Mic", IsPhysical = true,
            SensitiveResources = new[] { ToolSensitiveResources.Microphone }
        };
        var model = new ToolModelReference
        {
            ModelId = "test-model", Format = "onnx", RelativePath = "models/test.onnx", SizeBytes = 4096, RequiredRuntime = "onnxruntime"
        };
        var detection = new ToolDetectionResult
        {
            Label = "person", Confidence = 0.9, X = 1, Y = 2, Width = 30, Height = 40, FrameIndex = 7, SourceReference = reference
        };
        var ev = new ToolPerceptionEvent
        {
            EventId = "evt-1", EventType = ToolPerceptionEventTypes.ObjectDetected, OccurredAt = DateTimeOffset.Now,
            Source = "test", ProviderId = "test.provider", SessionId = "sess-1", Confidence = 0.9,
            Data = new JsonObject { ["label"] = "person" }, SourceReference = reference,
            RequiredPermission = ToolSensitiveResources.PermissionFor(ToolSensitiveResources.Camera), RetentionSeconds = 0
        };
        Assert.Equal(ToolPerceptionEventTypes.ObjectDetected, ev.EventType);
        Assert.True(ToolPerceptionEventTypes.All.Contains(ev.EventType));
        Assert.Equal("person", ev.Data!["label"]!.GetValue<string>());
        Assert.Equal(0, ev.RetentionSeconds);
        Assert.Equal("camera.access", ev.RequiredPermission);
        Assert.Equal(ToolDataTypes.AudioStream, stream.DataType);
        Assert.True(device.IsPhysical);
        Assert.Equal("onnxruntime", model.RequiredRuntime);
        Assert.Equal(0.9, detection.Confidence, 3);
        Assert.Equal(reference, detection.SourceReference);
        // Контракти серіалізуються у JSON без циклів і без бінарного вмісту.
        var json = JsonSerializer.Serialize(ev);
        Assert.Contains("ObjectDetected", json);
        Assert.DoesNotContain("base64", json, StringComparison.OrdinalIgnoreCase);
    }

    // ==================== 5. каталог можливостей: PLANNED / AVAILABLE / BLOCKED / ACTIVE ====================

    [Fact]
    public async Task Capabilities_PlannedNeverAvailable_BlockedForPolicy_ActiveWhileRunning()
    {
        using var ws = new TestWorkspace("pc-caps");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        var caps = broker.GetCapabilities();
        Assert.Equal(ToolCapabilityCatalog.All.Count, caps.Count);
        Assert.Equal(caps.Count, caps.Select(c => c.Capability).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // Заплановані можливості сприйняття: лише PLANNED, жодна не доступна й не заблокована.
        var planned = caps.Where(c => c.Planned).ToList();
        Assert.NotEmpty(planned);
        Assert.All(planned, c =>
        {
            Assert.Equal(ToolCapabilityStatuses.Planned, c.Status);
            Assert.False(c.Available);
            Assert.False(c.Active);
            Assert.False(c.Blocked);
            Assert.False(c.Registered);
        });
        Assert.All(planned, c => Assert.Contains(c.Namespace, new[] { "audio", "speech", "camera", "vision", "video", "perception", "ml" }));

        // Реалізовані можливості вбудованих інструментів — AVAILABLE із конкретними інструментами.
        foreach (var name in new[] { "tools.read", "system.read", "filesystem.read", "filesystem.write" })
        {
            var c = caps.First(x => x.Capability == name);
            Assert.Equal(ToolCapabilityStatuses.Available, c.Status);
            Assert.True(c.Available);
            Assert.NotEmpty(c.Tools);
            Assert.Contains(ToolProviders.BuiltIn, c.Providers);
        }
        // filesystem.write — рівень B: AVAILABLE (дозволено з підтвердженням), не BLOCKED.
        Assert.False(caps.First(x => x.Capability == "filesystem.write").Blocked);
        // ADVANCED-01F: filesystem.delete реалізовано через кошик (filesystem.trash/restore/list_trash) — AVAILABLE.
        var fsDelete = caps.First(x => x.Capability == "filesystem.delete");
        Assert.Equal(ToolCapabilityStatuses.Available, fsDelete.Status);
        Assert.True(fsDelete.Available);
        Assert.False(fsDelete.Blocked);
        Assert.Contains("filesystem.trash", fsDelete.Tools);
        Assert.Contains("filesystem.restore", fsDelete.Tools);

        // Заборонені на етапі можливості без інструментів лишаються PLANNED.
        foreach (var name in new[] { "network.read", "software.install", "gui.interact", "iot.write" })
        {
            var c = caps.First(x => x.Capability == name);
            Assert.NotEqual(ToolCapabilityStatuses.Available, c.Status);
            Assert.False(c.Available);
            Assert.Empty(c.Tools);
        }

        // BLOCKED: зареєстрований інструмент, який політика забороняє.
        broker.Registry.Register(new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.camera.snap", Name = "Camera snap", Category = ToolCategories.Camera,
                Capabilities = new[] { "camera.capture" }, RiskLevel = ToolRiskLevels.A
            }
        });
        var cam = broker.GetCapabilities().First(c => c.Capability == "camera.capture");
        Assert.Equal(ToolCapabilityStatuses.Blocked, cam.Status);
        Assert.True(cam.Blocked);
        Assert.False(cam.Available);
        Assert.True(cam.Registered);
        Assert.Contains("test.camera.snap", cam.Tools);

        // Розширюваність: власна можливість дозволеного інструмента з'являється як AVAILABLE,
        // а під час виконання — ACTIVE.
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new FakeTool
        {
            Descriptor = new()
            {
                ToolId = "test.active.tool", Name = "Active tool", Category = ToolCategories.Utility,
                Capabilities = new[] { "test.custom.cap" }, RiskLevel = ToolRiskLevels.A, TimeoutMs = 5000
            },
            Handler = async (_, _, ct) =>
            {
                started.TrySetResult(true);
                await gate.Task.WaitAsync(ct);
                return ToolExecutionOutcome.Ok(new JsonObject { ["done"] = true }, "done");
            }
        };
        broker.Registry.Register(slow);
        var custom = broker.GetCapabilities().First(c => c.Capability == "test.custom.cap");
        Assert.Equal(ToolCapabilityStatuses.Available, custom.Status);
        Assert.True(custom.Available);
        Assert.False(custom.Planned);

        var running = broker.ExecuteAsync(Input("test.active.tool"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var activeInfo = broker.GetCapabilities().First(c => c.Capability == "test.custom.cap");
        Assert.Equal(ToolCapabilityStatuses.Active, activeInfo.Status);
        Assert.True(activeInfo.Active);
        Assert.True(activeInfo.Available);
        gate.SetResult(true);
        var result = await running;
        Assert.True(result.Success);
        var after = broker.GetCapabilities().First(c => c.Capability == "test.custom.cap");
        Assert.Equal(ToolCapabilityStatuses.Available, after.Status);
        Assert.False(after.Active);

        // Статус брокера відображає обчислені лічильники можливостей.
        var status = broker.GetStatus();
        Assert.Equal(caps.Count + 1, status.CapabilitiesTotal); // + test.custom.cap
        Assert.Equal(status.CapabilitiesTotal, status.CapabilitiesAvailable + status.CapabilitiesBlocked + status.CapabilitiesPlanned);
        Assert.True(status.CapabilitiesBlocked >= 1);
        Assert.True(status.CapabilitiesPlanned >= ToolCapabilityCatalog.PlannedCount);
    }

    // ==================== 6. відсутність обов'язкових зовнішніх залежностей і пристроїв ====================

    [Fact]
    public async Task NoExternalPerceptionEnginesOrDevices_AreRequiredOrActivated()
    {
        using var ws = new TestWorkspace("pc-bare");
        using var app = NewApp(ws);
        var broker = app.ToolBroker!;

        // У чистому застосунку: лише вбудований провайдер, жодного зовнішнього рушія/моделі/пристрою.
        Assert.Single(broker.ListProviders());
        Assert.All(broker.ListProviders(), p =>
        {
            Assert.Equal(ToolProviders.BuiltIn, p.ProviderId);
            Assert.Empty(p.ExternalDependencies);
            Assert.False(p.RequiresPhysicalDevice);
            Assert.Empty(p.SensitiveResources);
        });
        Assert.False(Directory.Exists(Path.Combine(ws.Root, "models")));
        Assert.False(app.Config.ToolBroker.AllowPerception);

        // Усі вбудовані інструменти: жодного в категорії сприйняття, жодного чутливого ресурсу чи моделі.
        foreach (var d in broker.Registry.List())
        {
            Assert.False(ToolCategories.IsPerceptionCategory(d.Category), $"{d.ToolId} не має належати до категорій сприйняття");
            Assert.Empty(d.SensitiveResources);
            Assert.Empty(d.RequiredModels);
            Assert.False(d.RequiresPhysicalDevice);
            Assert.True(d.SupportsCpu);
            Assert.True(d.ExecutionMode == ToolExecutionModes.OneShot);
            Assert.DoesNotContain(d.Capabilities, c => ToolCapabilityNamespaces.IsPerceptionCapability(c));
        }

        // Усі заплановані можливості сприйняття оголошені, але не реалізовані (PLANNED).
        var caps = broker.GetCapabilities();
        foreach (var ns in new[] { "audio", "speech", "camera", "vision", "video", "perception", "ml" })
        {
            var nsCaps = caps.Where(c => c.Namespace == ns).ToList();
            Assert.NotEmpty(nsCaps);
            Assert.All(nsCaps, c =>
            {
                Assert.Equal(ToolCapabilityStatuses.Planned, c.Status);
                Assert.False(c.Available);
                Assert.Empty(c.Tools);
            });
        }

        // Жоден інструмент сприйняття/пристрою не зареєстровано, жодна можливість не активна:
        // виконання звичайних інструментів не активує сприйняття й не змінює політику.
        foreach (var toolId in new[] { "system.info", "tools.list", "tools.capabilities" })
            Assert.True((await broker.ExecuteAsync(Input(toolId))).Success);
        var status = broker.GetStatus();
        Assert.False(status.AllowPerception || status.AllowShell || status.AllowNetwork || status.AllowExternalExecutables);
        Assert.All(broker.GetCapabilities(), c => Assert.False(c.Active));
        Assert.Single(broker.ListProviders());

        // Конфігурація з allowPerception=true відхиляється валідацією (пристрої не вмикаються прапорцем).
        var basePath = Path.Combine(ws.Root, "config", "nomad.json");
        var original = File.ReadAllText(basePath);
        File.WriteAllText(basePath, original.Replace("\"logging\"", "\"toolBroker\": { \"allowPerception\": true },\n          \"logging\""));
        var ex = Assert.Throws<NomadException>(() => NomadConfigLoader.Load(NomadPaths.Discover(ws.Root)));
        Assert.Equal(NomadErrorCodes.ConfigValidationFailed, ex.Error.Code);
        Assert.Contains("toolBroker.allowPerception", ex.Error.Message);
        File.WriteAllText(basePath, original);
    }

    // ==================== 7. API/CLI відображають стан провайдерів і можливостей ====================

    [Fact]
    public async Task ApiAndChat_ReflectTestProviderAndBlockedPerceptionCapability()
    {
        using var ws = new TestWorkspace("pc-api");
        ws.WriteBaseConfig(port: TestWorkspace.FreePort());
        ws.CopyWebUi();
        using var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
        var broker = app.ToolBroker!;
        broker.RegisterProvider(new TestProvider
        {
            Descriptor = new()
            {
                ProviderId = "test.provider", DisplayName = "Test Provider", Version = "0.1.0",
                Kind = "test-double", Status = ToolProviderStatuses.Available,
                Capabilities = new[] { "audio.capture", "speech.recognize" }
            },
            Tools = new ITool[]
            {
                new FakeTool
                {
                    Descriptor = new()
                    {
                        ToolId = "test.provider.listen", Name = "Listen", Category = ToolCategories.Audio,
                        Capabilities = new[] { "audio.capture" }, RiskLevel = ToolRiskLevels.A,
                        Permission = PermissionScopes.None, ProviderId = "test.provider",
                        SensitiveResources = new[] { ToolSensitiveResources.Microphone }
                    }
                }
            }
        });

        await using var host = await NomadApiHost.StartAsync(app);
        using var http = new HttpClient { BaseAddress = new Uri(host.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);

        using (var resp = await http.GetAsync("/api/tools/providers"))
        {
            Assert.True(resp.IsSuccessStatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());
            var tp = doc.RootElement.GetProperty("providers").EnumerateArray().First(p => p.GetProperty("providerId").GetString() == "test.provider");
            Assert.Equal("AVAILABLE", tp.GetProperty("status").GetString());
            Assert.False(tp.GetProperty("isBuiltIn").GetBoolean());
        }
        using (var resp = await http.GetAsync("/api/tools/capabilities?namespace=audio"))
        {
            Assert.True(resp.IsSuccessStatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var list = doc.RootElement.GetProperty("capabilities").EnumerateArray().ToList();
            var capture = list.First(c => c.GetProperty("capability").GetString() == "audio.capture");
            Assert.Equal("BLOCKED", capture.GetProperty("status").GetString());
            Assert.True(capture.GetProperty("blocked").GetBoolean());
            Assert.False(capture.GetProperty("available").GetBoolean());
            var others = list.Where(c => c.GetProperty("capability").GetString() != "audio.capture").ToList();
            Assert.All(others, c => Assert.Equal("PLANNED", c.GetProperty("status").GetString()));
        }
        using (var resp = await http.GetAsync("/api/tools/status"))
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal(2, doc.RootElement.GetProperty("providersRegistered").GetInt32());
            Assert.True(doc.RootElement.GetProperty("capabilitiesBlocked").GetInt32() >= 1);
            Assert.False(doc.RootElement.GetProperty("allowPerception").GetBoolean());
        }

        // Команда /tools providers і /tools capabilities показують тестового провайдера та BLOCKED.
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/messages"))
        {
            req.Content = new StringContent(JsonSerializer.Serialize(new { text = "/tools providers", language = "uk" }), Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var text = doc.RootElement.GetProperty("command").GetProperty("text").GetString()!;
            Assert.Contains("test.provider", text);
            Assert.Contains("AVAILABLE", text);
        }
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/messages"))
        {
            req.Content = new StringContent(JsonSerializer.Serialize(new { text = "/tools capabilities namespace=audio", language = "uk" }), Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var cmd = doc.RootElement.GetProperty("command");
            var arr = cmd.GetProperty("toolCapabilities").EnumerateArray().ToList();
            var capture = arr.First(c => c.GetProperty("capability").GetString() == "audio.capture");
            Assert.Equal("BLOCKED", capture.GetProperty("status").GetString());
            Assert.Contains("BLOCKED", cmd.GetProperty("text").GetString());
            Assert.Contains("test.provider.listen", cmd.GetProperty("text").GetString());
        }
    }
}
