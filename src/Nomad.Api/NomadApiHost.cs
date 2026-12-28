using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nomad.Ai;
using Nomad.Chat;
using Nomad.Chat.Documents;
using Nomad.Chat.Gpu;
using Nomad.Chat.Tools;
using Nomad.Chat.Translation;
using Nomad.Core.Errors;

namespace Nomad.Api;

/// <summary>
/// Локальний HTTP-сервер NOMAD 2.1 (CORE-01): слухає лише 127.0.0.1 (loopback), без доступу з LAN.
/// /health відкритий; /status і всі користувацькі операції /api/* захищені токеном із config/nomad.local.json
/// (заголовок X-Nomad-Token) або HttpOnly-сесією, яку браузер отримує разом із WEB CHAT.
/// Токен ніколи не потрапляє у статичні файли, URL або журнали.
/// </summary>
public sealed class NomadApiHost : IAsyncDisposable
{
    private const string SessionCookieName = "nomad_session";
    private const string TokenHeaderName = "X-Nomad-Token";
    private const long MaxRequestBodyBytes = 64 * 1024 * 1024;
    private const int MaxBatchFiles = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] Commands =
    {
        "/help", "/info", "/status", "/capabilities", "/new", "/history", "/open", "/search", "/lang",
        "/clear", "/translate", "/memory", "/docs", "/import", "/ai", "/embedding", "/orchestrator", "/plan", "/tools", "/browser", "/web", "/exit"
    };

    private readonly NomadApplication _app;
    private readonly string _sessionSecret;
    private WebApplication? _web;

    public SystemStatusService StatusService { get; }
    public ApiRuntimeInfo Runtime { get; private set; }

    private NomadApiHost(NomadApplication app)
    {
        _app = app;
        _sessionSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        StatusService = new SystemStatusService(app);
        Runtime = new ApiRuntimeInfo(app.Config.Api.Port, "", false, DateTimeOffset.Now);
    }

    public static async Task<NomadApiHost> StartAsync(NomadApplication app, CancellationToken cancellationToken = default)
    {
        var host = new NomadApiHost(app);
        await host.StartCoreAsync(cancellationToken);
        return host;
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        var port = _app.Config.Api.Port;
        EnsurePortFree(port);
        var startedAt = DateTimeOffset.Now;
        var baseUrl = $"http://127.0.0.1:{port}";

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = "Nomad.Api",
            ContentRootPath = _app.Paths.Root
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            // Лише loopback: LAN-доступ не відкривається навіть випадково.
            options.Listen(IPAddress.Loopback, port);
            options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            options.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        });

        var web = builder.Build();

        // Єдиний обробник помилок: структурована відповідь NOMAD для API, CLI та WEB CHAT.
        web.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (LocalAiException ex)
            {
                var error = ex.ToNomadException().Error;
                _app.Logger.LogError(error, ex);
                context.Response.StatusCode = MapStatusCode(error);
                await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
            }
            catch (EmbeddingException ex)
            {
                var error = ex.ToNomadException().Error;
                _app.Logger.LogError(error, ex);
                context.Response.StatusCode = MapStatusCode(error);
                await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
            }
            catch (NomadException ex)
            {
                _app.Logger.LogError(ex.Error, ex);
                context.Response.StatusCode = MapStatusCode(ex.Error);
                await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = ex.Error.ToDto() });
            }
            catch (BadHttpRequestException ex)
            {
                var error = new NomadError
                {
                    Code = NomadErrorCodes.ValidationFailed,
                    Category = ErrorCategory.Validation,
                    Message = $"Некоректний HTTP-запит: {ex.Message}",
                    Severity = ErrorSeverity.Low,
                    Recoverable = true
                };
                _app.Logger.Warn("api", $"Некоректний HTTP-запит: {ex.Message}");
                context.Response.StatusCode = ex.StatusCode > 0 ? ex.StatusCode : StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // Клієнт закрив з'єднання — відповідь не потрібна.
            }
            catch (Exception ex)
            {
                var error = new NomadError
                {
                    Code = NomadErrorCodes.ApiInternalError,
                    Category = ErrorCategory.Internal,
                    Message = "Внутрішня помилка API NOMAD.",
                    Severity = ErrorSeverity.Critical,
                    Recoverable = true,
                    Context = new Dictionary<string, string> { ["correlationId"] = context.TraceIdentifier }
                };
                _app.Logger.LogError(error, ex);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
            }
        });

        // Авторизація: /health і сторінка WEB CHAT відкриті; решта — токен або HttpOnly-сесія.
        web.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (IsPublicPath(context, path) || IsAuthorized(context))
            {
                await next(context);
                return;
            }

            var error = new NomadError
            {
                Code = NomadErrorCodes.ApiUnauthorized,
                Category = ErrorCategory.Api,
                Message = "Потрібна авторизація: передайте токен у заголовку X-Nomad-Token або відкрийте WEB CHAT у браузері.",
                Severity = ErrorSeverity.Low,
                Recoverable = true,
                Context = new Dictionary<string, string> { ["path"] = path }
            };
            _app.Logger.Warn("api", $"Неавторизований запит відхилено: {context.Request.Method} {path} (401).");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
        });

        Runtime = new ApiRuntimeInfo(port, baseUrl, true, startedAt);
        _app.SnapshotProvider = () => SystemSnapshotFactory.Build(_app, Runtime);

        MapRoutes(web);

        try
        {
            await web.StartAsync(cancellationToken);
        }
        catch (Exception ex) when (IsAddressInUse(ex))
        {
            await web.DisposeAsync();
            throw PortInUse(port, ex);
        }
        catch (Exception ex)
        {
            await web.DisposeAsync();
            throw NomadException.Create(
                NomadErrorCodes.ApiStartFailed, ErrorCategory.Api,
                $"Не вдалося запустити локальний API на {baseUrl}: {ex.Message}",
                ErrorSeverity.Critical, true,
                new Dictionary<string, string> { ["port"] = port.ToString() }, ex);
        }

        _web = web;
        _app.Logger.Info("api", $"Локальний API запущено: {baseUrl} (loopback only); /health відкритий, /status і /api/* захищені.");
    }

    private void MapRoutes(WebApplication web)
    {
        var chat = _app.ChatService;
        web.MapGet("/api/browser/status", () => Results.Json(new
        {
            capabilities = _app.ToolBroker?.Browser.Capabilities,
            sessions = _app.ToolBroker?.Browser.ListSessions()
        }));
        web.MapPost("/api/browser", async (HttpContext context) =>
        {
            var engine = _app.ToolBroker?.Browser;
            if (engine is null) return Results.StatusCode(503);
            try
            {
                var command = await ReadJsonAsync<Nomad.Chat.Web.Browser.BrowserCommand>(context);
                if (command is null) return Results.BadRequest(new { error = "INVALID_COMMAND" });
                var result = await Nomad.Chat.Web.Browser.BrowserCommands.ExecuteAsync(engine, command, context.RequestAborted);
                var browserJson = new JsonSerializerOptions(JsonOptions);
                browserJson.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
                return Results.Json(result, browserJson);
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or Nomad.Chat.Web.WebException)
            { return Results.BadRequest(new { error = "INVALID_BROWSER_REQUEST" }); }
        });

        web.MapGet("/health", () => Results.Json(StatusService.BuildHealth(Runtime)));
        web.MapGet("/favicon.ico", () => Results.NoContent());

        web.MapGet("/", (HttpContext context) =>
        {
            // HttpOnly-сесія для браузера: значення не є токеном із конфігурації та не потрапляє в JS/HTML.
            context.Response.Cookies.Append(SessionCookieName, _sessionSecret, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                Secure = false,
                IsEssential = true
            });
            context.Response.Headers.CacheControl = "no-store";
            var indexPath = Path.Combine(_app.Paths.WebDir, "index.html");
            if (File.Exists(indexPath))
                return Results.File(indexPath, "text/html; charset=utf-8");
            return Results.Text(
                "<!doctype html><meta charset=\"utf-8\"><title>NOMAD 2.1</title>" +
                "<h1>NOMAD ВІ 2.1 — CORE-01</h1><p>Інтерфейс WEB CHAT (web/index.html) відсутній. " +
                "Доступно: <a href=\"/health\">/health</a>; /status і /api/* потребують токена.</p>",
                "text/html; charset=utf-8");
        });

        web.MapGet("/status", () => Results.Json(StatusService.Build(Runtime)));

        // ---------- system info & capabilities ----------
        web.MapGet("/api/info", (HttpRequest request) =>
        {
            var settings = chat.GetSettings();
            var lang = request.Query["lang"].ToString();
            if (!ChatLanguages.IsSupported(lang)) lang = settings.UiLanguage;
            return Results.Json(new InfoResponse
            {
                Status = StatusService.Build(Runtime),
                Capabilities = chat.GetCapabilities(lang),
                Settings = settings,
                Commands = Commands
            });
        });

        web.MapGet("/api/capabilities", (HttpRequest request) =>
        {
            var settings = chat.GetSettings();
            var lang = request.Query["lang"].ToString();
            if (!ChatLanguages.IsSupported(lang)) lang = settings.UiLanguage;
            return Results.Json(new CapabilitiesResponse { Language = lang, Capabilities = chat.GetCapabilities(lang) });
        });

        // ---------- NOMAD Assistant Orchestrator (ADVANCED-01A) ----------
        web.MapGet("/api/orchestrator/status", () => Results.Json(chat.GetOrchestratorStatus()));

        // ---------- Task Planner (ADVANCED-01B): плани, кроки, залежності, прогрес, блокери, пропозиції ----------
        var planner = _app.TaskPlanner ?? throw new InvalidOperationException("Task Planner не ініціалізовано.");

        web.MapGet("/api/plans", (HttpRequest request) =>
        {
            var status = request.Query["status"].ToString();
            var conversationId = request.Query["conversationId"].ToString();
            var plans = planner.ListPlans(
                string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(conversationId) ? null : conversationId.Trim());
            return Results.Json(new PlansResponse { Plans = plans, Count = plans.Count });
        });

        web.MapPost("/api/plans", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<CreatePlanRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт плану.");
            var input = new TaskPlanCreateInput
            {
                Name = body.Name,
                Description = body.Description,
                Goal = body.Goal,
                OriginalRequest = body.OriginalRequest,
                Language = body.Language,
                ConversationId = body.ConversationId,
                MessageId = body.MessageId,
                Activate = body.Activate,
                Steps = body.Steps?.Select(ToStepInput).ToList()
            };
            return Results.Json(planner.CreatePlan(input, "user"));
        });

        web.MapGet("/api/plans/{id}", (string id) => Results.Json(planner.GetPlan(id)));

        web.MapPatch("/api/plans/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdatePlanRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт змін плану.");
            return Results.Json(planner.UpdatePlan(id, body.Name, body.Description, body.Goal, "user"));
        });

        web.MapDelete("/api/plans/{id}", (string id) =>
        {
            planner.DeletePlan(id, "user");
            return Results.Json(new DeletedResponse { Id = id });
        });

        web.MapGet("/api/plans/{id}/progress", (string id) =>
        {
            var plan = planner.GetPlan(id);
            return Results.Json(new PlanProgressResponse { PlanId = plan.Id, Progress = plan.Progress });
        });

        web.MapGet("/api/plans/{id}/blockers", (string id) =>
        {
            var plan = planner.GetPlan(id);
            return Results.Json(new PlanBlockersResponse { PlanId = plan.Id, Blockers = plan.Blockers, Count = plan.Blockers.Count });
        });

        // Статус плану: явні команди користувача (рівень B — лише за прямою дією).
        web.MapPost("/api/plans/{id}/status", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<SetPlanStatusRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Status))
                throw Validation("Очікувався JSON-об'єкт із полем status.");
            return Results.Json(planner.SetPlanStatus(id, body.Status, "user"));
        });
        web.MapPost("/api/plans/{id}/ready", (string id) => Results.Json(planner.SetPlanStatus(id, PlanStatuses.Ready, "user")));
        web.MapPost("/api/plans/{id}/start", (string id) => Results.Json(planner.SetPlanStatus(id, PlanStatuses.InProgress, "user")));
        web.MapPost("/api/plans/{id}/pause", (string id) => Results.Json(planner.PausePlan(id, "user")));
        web.MapPost("/api/plans/{id}/resume", (string id) => Results.Json(planner.ResumePlan(id, "user")));
        web.MapPost("/api/plans/{id}/cancel", (string id) => Results.Json(planner.CancelPlan(id, "user")));

        // Кроки плану.
        web.MapPost("/api/plans/{id}/steps", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<PlanStepInputRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт кроку.");
            return Results.Json(planner.AddStep(id, ToStepInput(body), "user"));
        });

        web.MapPatch("/api/plans/{id}/steps/{step}", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<PlanStepInputRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт змін кроку.");
            return Results.Json(planner.UpdateStep(id, step, ToStepInput(body), "user"));
        });

        web.MapDelete("/api/plans/{id}/steps/{step}", (string id, string step) =>
            Results.Json(planner.DeleteStep(id, step, "user")));

        web.MapPost("/api/plans/{id}/steps/{step}/move", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<MoveStepRequest>(context);
            if (body?.NewNumber is null) throw Validation("Очікувався JSON-об'єкт із полем newNumber.");
            return Results.Json(planner.MoveStep(id, step, body.NewNumber.Value, "user"));
        });

        web.MapPut("/api/plans/{id}/steps/{step}/dependencies", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<SetDependenciesRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із полем dependsOn (порожній список — без залежностей).");
            return Results.Json(planner.SetStepDependencies(id, step, body.DependsOn ?? Array.Empty<string>(), "user"));
        });

        web.MapPost("/api/plans/{id}/steps/{step}/start", (string id, string step) =>
            Results.Json(planner.StartStep(id, step, "user")));

        web.MapPost("/api/plans/{id}/steps/{step}/complete", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<CompleteStepRequest>(context);
            return Results.Json(planner.CompleteStep(id, step, body?.Result, body?.ConfirmWithoutResult ?? false, "user"));
        });

        web.MapPost("/api/plans/{id}/steps/{step}/fail", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<FailStepRequest>(context);
            return Results.Json(planner.FailStep(id, step, body?.Reason, "user"));
        });

        web.MapPost("/api/plans/{id}/steps/{step}/skip", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<FailStepRequest>(context);
            return Results.Json(planner.SkipStep(id, step, body?.Reason, "user"));
        });

        web.MapPost("/api/plans/{id}/steps/{step}/reopen", (string id, string step) =>
            Results.Json(planner.ReopenStep(id, step, "user")));

        web.MapPatch("/api/plans/{id}/steps/{step}/status", async (string id, string step, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ChangeStepStatusRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Status))
                throw Validation("Очікувався JSON-об'єкт із полем status.");
            return Results.Json(planner.ChangeStepStatus(id, step, body.Status, body.Note, body.ActualResult,
                body.ConfirmWithoutResult ?? false, "user"));
        });

        // Пропозиції змін: створення не змінює план; застосування — лише за явного підтвердження (confirm=true).
        web.MapPost("/api/plans/{id}/propose", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ProposeChangeRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Request))
                throw Validation("Очікувався JSON-об'єкт із полем request (запит на зміну плану).");
            var plan = planner.GetPlan(id);
            return Results.Json(await planner.ProposeChangeAsync(plan.Id, body.Request, body.Language,
                plan.ConversationId, context.RequestAborted));
        });

        web.MapGet("/api/plans/{id}/proposals", (string id) =>
        {
            var plan = planner.GetPlan(id);
            var proposals = planner.ListProposals(null, plan.Id);
            return Results.Json(new PlanProposalsResponse { Proposals = proposals, Count = proposals.Count });
        });

        web.MapGet("/api/plan-proposals", (HttpRequest request) =>
        {
            var status = request.Query["status"].ToString();
            var planId = request.Query["planId"].ToString();
            var proposals = planner.ListProposals(
                string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(planId) ? null : planId.Trim());
            return Results.Json(new PlanProposalsResponse { Proposals = proposals, Count = proposals.Count });
        });

        web.MapGet("/api/plan-proposals/{id}", (string id) => Results.Json(planner.GetProposal(id)));

        web.MapPost("/api/plan-proposals/{id}/apply", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ApplyProposalRequest>(context);
            // Без явного confirm=true застосування заборонено (PlanConfirmationRequired → 403).
            return Results.Json(planner.ApplyProposal(id, body?.Confirm ?? false, "user"));
        });

        web.MapPost("/api/plan-proposals/{id}/reject", (string id) =>
            Results.Json(planner.RejectProposal(id, "user")));

        // ---------- settings ----------
        web.MapGet("/api/settings", () => Results.Json(chat.GetSettings()));
        web.MapPut("/api/settings", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdateSettingsRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт налаштувань.");
            return Results.Json(chat.UpdateSettings(body.UiLanguage, body.ResponseLanguage));
        });

        // ---------- conversations & messages ----------
        web.MapGet("/api/conversations", () =>
            Results.Json(new ConversationsResponse { Conversations = chat.ListConversations() }));

        web.MapPost("/api/conversations", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<CreateConversationRequest>(context);
            return Results.Json(chat.CreateConversation(body?.Title, body?.Language));
        });

        web.MapGet("/api/conversations/{id}", (string id) => Results.Json(chat.GetConversation(id, includeMessages: true)));

        web.MapPatch("/api/conversations/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdateConversationRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із новою назвою розмови.");
            return Results.Json(chat.RenameConversation(id, body.Title));
        });

        web.MapDelete("/api/conversations/{id}", (string id) =>
        {
            chat.DeleteConversation(id);
            return Results.Json(new DeletedResponse { Id = id });
        });

        web.MapPost("/api/conversations/{id}/clear", (string id) =>
        {
            chat.ClearContext(id);
            var conversation = chat.GetConversation(id, includeMessages: false);
            return Results.Json(new ClearContextResponse
            {
                Cleared = true,
                ConversationId = id,
                ContextClearedAt = conversation.ContextClearedAt
            });
        });

        web.MapPost("/api/conversations/{id}/messages", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<SendMessageRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт повідомлення.");
            var result = await chat.SendAsync(id, body.Text, body.ClientMessageId, body.Language, context.RequestAborted, context.Request.Headers["X-Nomad-Source"].ToString());
            return Results.Json(result);
        });

        web.MapPost("/api/web-research/cancel", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SendMessageRequest>(context);
            if (string.IsNullOrWhiteSpace(body?.ConversationId)) return Results.BadRequest();
            return Results.Json(new { cancelled = chat.CancelWebResearch(body.ConversationId) });
        });

        web.MapPost("/api/messages", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SendMessageRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт повідомлення.");
            var result = await chat.SendAsync(body.ConversationId, body.Text, body.ClientMessageId, body.Language, context.RequestAborted, context.Request.Headers["X-Nomad-Source"].ToString());
            return Results.Json(result);
        });

        web.MapPost("/api/chat", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SendMessageRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт повідомлення.");
            var result = await chat.SendAsync(body.ConversationId, body.Text, body.ClientMessageId, body.Language, context.RequestAborted, context.Request.Headers["X-Nomad-Source"].ToString());
            return Results.Json(result);
        });

        // ---------- knowledge base ----------
        web.MapGet("/api/knowledge/search", (HttpRequest request) =>
        {
            var query = request.Query["q"].ToString();
            var limit = ParseLimit(request.Query["limit"], 5);
            var lang = request.Query["language"].ToString();
            if (!ChatLanguages.IsSupported(lang)) lang = chat.GetSettings().UiLanguage;
            var options = new SearchOptions
            {
                Origin = request.Query["origin"].ToString(),
                SourceType = request.Query["type"].ToString(),
                TitleOnly = IsTrue(request.Query["titleOnly"]),
                Mode = string.IsNullOrWhiteSpace(request.Query["mode"]) ? null : request.Query["mode"].ToString()
            };
            return Results.Json(chat.Search(query, limit, lang, options));
        });

        web.MapPost("/api/knowledge/search", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SearchRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт пошуку.");
            var limit = body.Limit is null ? 5 : Math.Clamp(body.Limit.Value, 1, 20);
            var lang = ChatLanguages.IsSupported(body.Language) ? body.Language! : chat.GetSettings().UiLanguage;
            var options = new SearchOptions
            {
                Origin = body.Origin,
                SourceType = body.Type,
                TitleOnly = body.TitleOnly ?? false,
                Mode = body.Mode
            };
            return Results.Json(chat.Search(body.Query, limit, lang, options));
        });

        web.MapGet("/api/knowledge/documents", (HttpRequest request) =>
        {
            var origin = request.Query["origin"].ToString();
            var type = request.Query["type"].ToString();
            if (origin.Equals("all", StringComparison.OrdinalIgnoreCase)) origin = "";
            if (type.Equals("all", StringComparison.OrdinalIgnoreCase)) type = "";
            if (origin.Length > 0 && !KnowledgeOrigins.All.Contains(origin.Trim().ToUpperInvariant()))
                throw Validation($"origin: дозволено {string.Join("/", KnowledgeOrigins.All)} (отримано '{origin}').");
            if (type.Length > 0 && !KnowledgeSourceTypes.All.Contains(type.Trim().ToLowerInvariant()))
                throw Validation($"type: дозволено {string.Join("/", KnowledgeSourceTypes.All)} (отримано '{type}').");
            return Results.Json(new DocumentsResponse { Documents = chat.ListDocuments(origin, type) });
        });

        web.MapGet("/api/knowledge/documents/{id}", (string id) => Results.Json(chat.GetDocument(id)));

        web.MapPost("/api/knowledge/documents", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<ImportDocumentRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт документа.");
            var result = chat.ImportDocument(body.Filename, body.Title, body.Content ?? "", body.Language, body.Origin);
            if (!result.Success) throw ImportError(result);
            return Results.Json(result);
        });

        // Оновлення назви/тексту документа з переіндексацією (лише несистемні документи).
        web.MapPut("/api/knowledge/documents/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdateDocumentRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт змін документа.");
            var result = chat.UpdateDocument(id, body.Title, body.Content, body.Language);
            if (!result.Success) throw ImportError(result);
            return Results.Json(result);
        });

        // Завантаження файлу будь-якого підтримуваного формату (TXT, MD, PDF, DOCX, RTF):
        // тіло — сирі байти файлу, ім'я файлу — X-Filename (URL-encoded).
        web.MapPost("/api/knowledge/upload", async (HttpContext context) =>
        {
            var filename = DecodeHeader(context.Request.Headers["X-Filename"].ToString());
            var title = DecodeHeader(context.Request.Headers["X-Title"].ToString());
            var origin = context.Request.Headers["X-Origin"].ToString();
            var language = context.Request.Headers["X-Language"].ToString();

            var isBinary = DocumentFormats.TryDetect(filename, out var fmt) && DocumentFormats.IsBinary(fmt);
            var maxBytes = isBinary ? _app.Config.Chat.MaxUploadBytes : _app.Config.Chat.MaxDocumentBytes;
            if (context.Request.ContentLength is long declared && declared > maxBytes)
                throw TooLarge(maxBytes);

            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                if (buffer.Length + read > maxBytes) throw TooLarge(maxBytes);
                buffer.Write(chunk, 0, read);
            }

            if (buffer.Length == 0)
                throw ImportError(new ImportDocumentResult
                {
                    ErrorCode = NomadErrorCodes.KbEmptyDocument,
                    Message = "Документ порожній: файл не містить тексту."
                });

            var result = chat.ImportFile(
                string.IsNullOrWhiteSpace(filename) ? null : filename,
                buffer.ToArray(),
                string.IsNullOrWhiteSpace(title) ? null : title,
                string.IsNullOrWhiteSpace(language) ? null : language,
                string.IsNullOrWhiteSpace(origin) ? null : origin,
                "upload");
            if (!result.Success) throw ImportError(result);
            return Results.Json(result);
        });

        // Пакетний імпорт (multipart/form-data, поле files): помилка одного файлу не перериває інші.
        web.MapPost("/api/knowledge/upload-batch", async (HttpContext context) =>
        {
            if (!context.Request.HasFormContentType)
                throw Validation("Очікувався multipart/form-data із файлами у полі 'files'.");
            if (context.Request.ContentLength is long declared && declared > MaxRequestBodyBytes)
                throw TooLarge((int)MaxRequestBodyBytes);

            IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(context.RequestAborted);
            }
            catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
            {
                throw Validation($"Некоректна форма завантаження: {ex.Message}");
            }

            var origin = form["origin"].ToString();
            var language = form["language"].ToString();
            var maxUpload = _app.Config.Chat.MaxUploadBytes;
            var slots = new List<BatchImportItem?>();
            var files = new List<(string Filename, byte[] Content)>();
            foreach (var file in form.Files.Take(MaxBatchFiles))
            {
                var name = Path.GetFileName(file.FileName ?? "").Trim();
                if (name.Length == 0)
                {
                    slots.Add(new BatchImportItem
                    {
                        Filename = "", Success = false, Message = "Не вказано ім'я файлу.",
                        ErrorCode = NomadErrorCodes.ValidationFailed
                    });
                    continue;
                }
                if (file.Length > maxUpload)
                {
                    slots.Add(new BatchImportItem
                    {
                        Filename = name, Success = false,
                        Message = $"Файл завеликий: {file.Length} байт. Максимум — {maxUpload} байт.",
                        ErrorCode = NomadErrorCodes.KbDocumentTooLarge
                    });
                    continue;
                }
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms, context.RequestAborted);
                files.Add((name, ms.ToArray()));
                slots.Add(null);
            }

            var batch = files.Count > 0
                ? chat.ImportBatch(files, language, origin, "web upload")
                : new BatchImportResult();
            var merged = new List<BatchImportItem>(slots.Count);
            var index = 0;
            foreach (var slot in slots)
                merged.Add(slot ?? batch.Results[index++]);
            var imported = merged.Count(r => r.Success && !r.Duplicate);
            var duplicates = merged.Count(r => r.Duplicate);
            var failed = merged.Count(r => !r.Success);
            return Results.Json(new BatchImportResult
            {
                Total = merged.Count, Imported = imported, Duplicates = duplicates, Failed = failed,
                Results = merged,
                Message = merged.Count == 0
                    ? "Файли не вибрано."
                    : $"Імпорт завершено: додано {imported}, дублікатів {duplicates}, помилок {failed} із {merged.Count}."
            });
        });

        web.MapDelete("/api/knowledge/documents/{id}", (string id) =>
        {
            chat.DeleteDocument(id);
            return Results.Json(new DeletedResponse { Id = id });
        });

        // ---------- memory (MEMORY-01: довготривала пам'ять, пошук, контекст, ідентичність) ----------
        web.MapGet("/api/memory", (HttpRequest request) =>
        {
            var status = request.Query["status"].ToString();
            var category = request.Query["category"].ToString();
            var reliability = request.Query["reliability"].ToString();
            var q = request.Query["q"].ToString();
            var includeSystem = IsTrue(request.Query["includeSystem"]);
            var lang = chat.GetSettings().UiLanguage;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var found = chat.SearchMemory(q, status, category, reliability, includeSystem, 20, lang);
                return Results.Json(new MemoryListResponse { Drafts = found.Results, Count = found.Count });
            }
            var items = chat.ListMemory(status, category, reliability, includeSystem);
            return Results.Json(new MemoryListResponse { Drafts = items, Count = items.Count });
        });

        web.MapGet("/api/memory/search", (HttpRequest request) =>
        {
            var limit = ParseLimit(request.Query["limit"], 10);
            var includeSystem = IsTrue(request.Query["includeSystem"]);
            var lang = chat.GetSettings().UiLanguage;
            return Results.Json(chat.SearchMemory(
                request.Query["q"].ToString(),
                request.Query["status"].ToString(),
                request.Query["category"].ToString(),
                request.Query["reliability"].ToString(),
                includeSystem, limit, lang));
        });

        web.MapGet("/api/memory/identity", () =>
        {
            var items = chat.ListMemoryIdentity();
            return Results.Json(new MemoryListResponse { Drafts = items, Count = items.Count });
        });

        web.MapGet("/api/memory/export", (HttpContext context) =>
        {
            var export = chat.ExportMemory(includeIdentity: false);
            var json = JsonSerializer.Serialize(export, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            var fileName = $"nomad-memory-export-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            context.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
            return Results.Text(json, "application/json; charset=utf-8");
        });

        // Контекст пам'яті (лише APPROVED, без DRAFT/REJECTED/UNVERIFIED) — для перевірки того, що бачить CHAT/LLM.
        web.MapGet("/api/memory/context", (HttpRequest request) =>
        {
            var q = request.Query["q"].ToString();
            int? maxTokens = int.TryParse(request.Query["maxTokens"], out var mt) ? Math.Clamp(mt, 64, 2000) : null;
            var categories = request.Query["category"].ToString();
            string[]? cats = string.IsNullOrWhiteSpace(categories)
                ? null
                : categories.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return Results.Json(chat.BuildMemoryContext(q, maxTokens, cats));
        });

        // ---------- memory suggestions (ADVANCED-01C: пропозиції пам'яті, лише DRAFT → рішення користувача) ----------
        web.MapGet("/api/memory/suggestions", (HttpRequest request) =>
        {
            var status = request.Query["status"].ToString();
            var conflictsOnly = IsTrue(request.Query["conflicts"]);
            var limit = int.TryParse(request.Query["limit"], out var parsed) ? Math.Clamp(parsed, 1, 500) : 200;
            return Results.Json(chat.ListMemorySuggestions(status, conflictsOnly, limit));
        });

        web.MapGet("/api/memory/suggestions/summary", () => Results.Json(chat.GetMemorySuggestionSummary()));

        web.MapGet("/api/memory/suggestions/conflicts", () =>
            Results.Json(chat.ListMemorySuggestions(status: null, conflictsOnly: true, limit: 500)));

        web.MapGet("/api/memory/conflicts", () =>
            Results.Json(chat.ListMemorySuggestions(status: null, conflictsOnly: true, limit: 500)));

        web.MapPost("/api/memory/suggestions/categories/refuse", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<MemorySuggestionCategoryRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Category))
                throw Validation("Очікувався JSON-об'єкт із полем category.");
            var category = body.Category.Trim().ToUpperInvariant();
            chat.RefuseMemorySuggestionCategory(category);
            return Results.Json(new MemorySuggestionCategoryResponse { Category = category, Refused = true });
        });

        web.MapPost("/api/memory/suggestions/categories/allow", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<MemorySuggestionCategoryRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Category))
                throw Validation("Очікувався JSON-об'єкт із полем category.");
            var category = body.Category.Trim().ToUpperInvariant();
            var removed = chat.AllowMemorySuggestionCategory(category);
            return Results.Json(new MemorySuggestionCategoryResponse { Category = category, Removed = removed });
        });

        web.MapGet("/api/memory/suggestions/{id}", (string id) => Results.Json(chat.GetMemorySuggestion(id)));

        web.MapPatch("/api/memory/suggestions/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdateMemorySuggestionRequest>(context);
            if (body is null)
                throw Validation("Очікувався JSON-об'єкт змін пропозиції пам'яті (content, category, title).");
            return Results.Json(chat.EditMemorySuggestion(id, body.Content, body.Category, body.Title));
        });

        web.MapPost("/api/memory/suggestions/{id}/approve", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<MemorySuggestionDecisionRequest>(context);
            return Results.Json(chat.ApproveMemorySuggestion(id, body?.ConflictAction, body?.Reason));
        });

        web.MapPost("/api/memory/suggestions/{id}/reject", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<MemorySuggestionDecisionRequest>(context);
            return Results.Json(chat.RejectMemorySuggestion(id, body?.Reason));
        });

        web.MapPost("/api/memory/suggestions/{id}/allow", (string id) =>
            Results.Json(chat.AllowMemorySuggestion(id)));

        web.MapGet("/api/memory/{id}", (string id) => Results.Json(chat.GetMemory(id)));

        web.MapPost("/api/memory", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<CreateMemoryRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт запису пам'яті.");
            return Results.Json(chat.CreateMemory(
                body.Category, body.Content, body.Title, body.Source, body.Reliability, body.Confidence,
                body.SourceRef, body.ProjectRef, body.ConversationId, body.MessageId, body.Approve ?? false));
        });

        web.MapPatch("/api/memory/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<UpdateMemoryRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт змін запису пам'яті.");
            return Results.Json(chat.UpdateMemory(id, body.Title, body.Content, body.Category, body.Reliability,
                body.SourceRef, body.ProjectRef));
        });

        web.MapPost("/api/memory/{id}/approve", (string id) =>
            Results.Json(chat.SetMemoryStatus(id, MemoryStatuses.Approved)));

        web.MapPost("/api/memory/{id}/reject", (string id) =>
            Results.Json(chat.SetMemoryStatus(id, MemoryStatuses.Rejected)));

        web.MapDelete("/api/memory/{id}", (string id) =>
        {
            chat.DeleteMemory(id);
            return Results.Json(new DeletedResponse { Id = id });
        });

        // ---------- local AI (AI-LOCAL-01: llama.cpp, GGUF, AUTO/BASIC/MANUAL) ----------
        var localAi = _app.Ai.LocalAi;

        web.MapGet("/api/ai/status", () => Results.Json(localAi.GetState()));

        web.MapGet("/api/ai/models", () => Results.Json(localAi.ListModels()));

        web.MapGet("/api/ai/current", () => Results.Json(localAi.GetCurrent()));

        web.MapPost("/api/ai/mode", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SetAiModeRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із полем mode (AUTO, BASIC або MANUAL).");
            return Results.Json(localAi.SetMode(body.Mode));
        });

        web.MapPost("/api/ai/select", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SelectAiModelRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                throw Validation("Очікувався JSON-об'єкт із полем id моделі.");
            return Results.Json(localAi.SelectModel(body.Id));
        });

        web.MapPost("/api/ai/start", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<StartAiRequest>(context);
            return Results.Json(await localAi.StartAsync(body?.Id, context.RequestAborted));
        });

        web.MapPost("/api/ai/stop", () => Results.Json(localAi.Stop()));

        // ---------- Wave 1: HYBRID COMPUTE ENGINE & EXECUTION MODES (єдиний контракт CLI/WEB) ----------
        var gpuModule = _app.Gpu;

        web.MapGet("/api/gpu/status", () => Results.Json(gpuModule.GetWave1Status()));

        web.MapGet("/api/gpu/devices", () => Results.Json(gpuModule.GetDevicesReport()));

        web.MapGet("/api/gpu/workloads", () => Results.Json(gpuModule.GetWorkloadsReport()));

        web.MapGet("/api/gpu/memory", () => Results.Json(gpuModule.GetMemoryReport()));

        web.MapPost("/api/gpu/memory/release", () =>
        {
            var released = gpuModule.ReleaseIdle("запит WEB /api/gpu/memory/release");
            return Results.Json(new { ok = true, released, memory = gpuModule.GetMemoryReport() });
        });

        web.MapGet("/api/gpu/opportunity", () => Results.Json(gpuModule.GetOpportunityReport()));

        web.MapGet("/api/gpu/paired", () =>
        {
            var last = gpuModule.GetLastPairedReport();
            return Results.Json(last ?? new GpuPairedComparisonReport { Status = "NONE", ReasonCode = GpuWave1Codes.None, Reason = "парне порівняння p95 ще не виконувалося (/gpu p95 run)." });
        });

        web.MapPost("/api/gpu/mode", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SetGpuModeRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із полем mode (BASIC, AUTO або MANUAL).");
            var result = gpuModule.SetExecutionMode(body.Mode);
            if (!result.Ok) throw Validation(result.Error);
            return Results.Json(new { ok = true, result, status = gpuModule.GetWave1Status() });
        });

        web.MapPost("/api/gpu/report", () =>
        {
            var hardware = gpuModule.SaveReport();
            var wave1 = gpuModule.SaveWave1Report();
            return Results.Json(new { ok = hardware is not null, hardware, wave1 });
        });

        // ---------- NOMAD EMBEDDING ENGINE (EMBEDDING-01: embeddings, індекс, семантика, гібридний пошук) ----------
        var embedding = _app.Embedding;

        web.MapGet("/api/embedding/status", () => Results.Json(embedding.GetState()));

        web.MapGet("/api/embedding/model", () => Results.Json(embedding.GetModelInfo()));

        web.MapPost("/api/embedding/embed", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<EmbeddingTextRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із полем text.");
            return Results.Json(await embedding.EmbedTextAsync(body.Text, body.Kind ?? "query", body.IncludeVector ?? false, context.RequestAborted));
        });

        web.MapGet("/api/embedding/search", async (HttpRequest request, HttpContext context) =>
        {
            var lang = request.Query["language"].ToString();
            if (!ChatLanguages.IsSupported(lang)) lang = chat.GetSettings().UiLanguage;
            var req = new EmbeddingSearchRequest
            {
                Query = request.Query["q"].ToString(),
                Limit = ParseLimit(request.Query["limit"], 5),
                Mode = request.Query["mode"].ToString(),
                Origin = request.Query["origin"].ToString(),
                SourceType = request.Query["type"].ToString(),
                IncludeMemory = !IsFalse(request.Query["includeMemory"]),
                IncludeKnowledge = !IsFalse(request.Query["includeKnowledge"]),
                Language = lang
            };
            return Results.Json(await embedding.SearchAsync(req, context.RequestAborted));
        });

        web.MapPost("/api/embedding/search", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<EmbeddingSearchRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт пошуку (query, limit, mode…).");
            var req = new EmbeddingSearchRequest
            {
                Query = body.Query ?? "",
                Limit = Math.Clamp(body.Limit <= 0 ? 5 : body.Limit, 1, 20),
                Mode = body.Mode,
                Origin = body.Origin,
                SourceType = body.SourceType,
                IncludeMemory = body.IncludeMemory,
                IncludeKnowledge = body.IncludeKnowledge,
                Language = ChatLanguages.IsSupported(body.Language) ? body.Language : chat.GetSettings().UiLanguage
            };
            return Results.Json(await embedding.SearchAsync(req, context.RequestAborted));
        });

        web.MapPost("/api/embedding/index", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<EmbeddingIndexRequest>(context);
            return Results.Json(embedding.StartIndexAll(body?.Rebuild ?? false));
        });

        web.MapPost("/api/embedding/rebuild", () => Results.Json(embedding.StartIndexAll(true)));

        web.MapPost("/api/embedding/index/{documentId}", async (string documentId, HttpContext context) =>
            Results.Json(await embedding.IndexDocumentAsync(documentId, context.RequestAborted)));

        web.MapPost("/api/embedding/stop", () => Results.Json(embedding.StopIndexing()));

        web.MapDelete("/api/embedding/index", () => Results.Json(embedding.DeleteIndex()));

        web.MapPost("/api/embedding/mode", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<SetEmbeddingModeRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт із полем mode (AUTO, FTS_ONLY, SEMANTIC_ONLY, HYBRID).");
            return Results.Json(embedding.SetMode(body.Mode));
        });

        // ---------- translation (ADVANCED-01D: NOMAD TRANSLATION ENGINE) ----------
        var translation = _app.Translation;
        web.MapGet("/api/translation/status", () => Results.Json(translation.GetStatus()));

        web.MapGet("/api/translation/languages", () => Results.Json(new TranslationLanguagesResponse
        {
            Languages = translation.GetLanguages(),
            Directions = translation.GetDirections(),
            DefaultSourceLanguage = _app.Config.Translation.DefaultSourceLanguage,
            DefaultTargetLanguage = _app.Config.Translation.DefaultTargetLanguage,
            DefaultEngine = _app.Config.Translation.DefaultEngine,
            AllowCloud = _app.Config.Translation.AllowCloud
        }));

        web.MapGet("/api/translation/engines", () => Results.Json(new TranslationEnginesResponse
        {
            Engines = translation.GetEngines(),
            DefaultEngine = _app.Config.Translation.DefaultEngine,
            AllowCloud = _app.Config.Translation.AllowCloud
        }));

        web.MapPost("/api/translation/detect", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<TranslationDetectRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Text))
                throw Validation("Очікувався JSON-об'єкт із непорожнім полем text.");
            return Results.Json(TranslationDetectionDto.From(translation.Detect(body.Text)));
        });

        web.MapPost("/api/translation/translate", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<TranslationTranslateRequest>(context);
            if (body is null || string.IsNullOrWhiteSpace(body.Text))
                throw Validation("Очікувався JSON-об'єкт із непорожнім полем text.");
            var outcome = await translation.TranslateAsync(
                new TranslationInput(body.Text, body.SourceLanguage, body.TargetLanguage, body.Engine, body.ConversationId),
                context.RequestAborted);
            if (!outcome.Success && outcome.Status is TranslationOutcomeStatuses.EmptyText or TranslationOutcomeStatuses.TextTooLong
                    or TranslationOutcomeStatuses.UnsupportedLanguage or TranslationOutcomeStatuses.UnsupportedDirection)
                throw TranslationError(outcome.Status, outcome.Message);
            return Results.Json(TranslationResponseDto.From(outcome));
        });

        // Переклад документа (TXT/Markdown/звичайний текст): тіло — сирі байти файлу,
        // ім'я та мови — X-Filename / X-Source-Language / X-Target-Language (URL-encoded). Оригінал не змінюється.
        web.MapPost("/api/translation/document", async (HttpContext context) =>
        {
            var filename = DecodeHeader(context.Request.Headers["X-Filename"].ToString());
            var sourceLang = DecodeHeader(context.Request.Headers["X-Source-Language"].ToString());
            var targetLang = DecodeHeader(context.Request.Headers["X-Target-Language"].ToString());
            var maxBytes = _app.Config.Chat.MaxDocumentBytes;
            if (context.Request.ContentLength is long declared && declared > maxBytes)
                throw NomadException.Create(NomadErrorCodes.TranslationDocumentTooLarge, ErrorCategory.Translation,
                    $"Документ завеликий для перекладу: максимум {maxBytes} байт.", ErrorSeverity.Low, true);
            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    throw NomadException.Create(NomadErrorCodes.TranslationDocumentTooLarge, ErrorCategory.Translation,
                        $"Документ завеликий для перекладу: максимум {maxBytes} байт.", ErrorSeverity.Low, true);
                buffer.Write(chunk, 0, read);
            }
            if (buffer.Length == 0) throw Validation("Документ порожній: файл не містить тексту.");
            var documentResult = await translation.TranslateDocumentAsync(buffer.ToArray(), null,
                string.IsNullOrWhiteSpace(filename) ? null : filename,
                string.IsNullOrWhiteSpace(sourceLang) ? null : sourceLang,
                string.IsNullOrWhiteSpace(targetLang) ? null : targetLang,
                null, context.RequestAborted);
            if (!documentResult.Success && documentResult.Status == TranslationOutcomeStatuses.UnsupportedFormat)
                throw TranslationError(documentResult.Status, documentResult.Message);
            return Results.Json(documentResult);
        });

        // Застарілий сумісний маршрут (CORE-01/ADVANCED-01A): делегує у Translation Engine.
        web.MapPost("/api/translate", async (HttpContext context) =>
        {
            var body = await ReadJsonAsync<TranslateRequest>(context);
            if (body is null) throw Validation("Очікувався JSON-об'єкт перекладу.");
            return Results.Json(chat.Translate(body.Text, body.From, body.To));
        });

        // ---------- Tool Broker (ADVANCED-01E): інструменти, запити, підтвердження, історія ----------
        // Доступ лише через захищений /api/* (loopback + токен/сесія). API не виконує інструменти рівня B
        // без явного підтвердження: execute лише створює запит WAITING_APPROVAL, виконання — після approve.
        var toolBroker = _app.ToolBroker ?? throw new InvalidOperationException("Tool Broker не ініціалізовано.");

        web.MapGet("/api/tools/status", () => Results.Json(toolBroker.GetStatus()));

        // Доповнення Perception Readiness: каталог можливостей і провайдери (лише читання, під захистом /api/*).
        web.MapGet("/api/tools/capabilities", (HttpRequest request) =>
        {
            var ns = NullIfBlank(request.Query["namespace"]);
            var st = NullIfBlank(request.Query["status"]);
            var all = toolBroker.GetCapabilities();
            var list = all.Where(c =>
                (ns is null || string.Equals(c.Namespace, ns, StringComparison.OrdinalIgnoreCase)) &&
                (st is null || string.Equals(c.Status, st, StringComparison.OrdinalIgnoreCase))).ToList();
            return Results.Json(new ToolCapabilitiesResponse
            {
                Capabilities = list,
                Count = list.Count,
                Available = list.Count(c => c.Available),
                Blocked = list.Count(c => c.Blocked),
                Planned = list.Count(c => c.Status == ToolCapabilityStatuses.Planned)
            });
        });

        web.MapGet("/api/tools/providers", () =>
        {
            var providers = toolBroker.ListProviders();
            return Results.Json(new ToolProvidersResponse { Providers = providers, Count = providers.Count });
        });

        web.MapGet("/api/tools", (HttpRequest request) =>
        {
            var filter = new ToolFilter
            {
                Category = NullIfBlank(request.Query["category"]),
                RiskLevel = NullIfBlank(request.Query["risk"]) ?? NullIfBlank(request.Query["riskLevel"]),
                Availability = NullIfBlank(request.Query["availability"]),
                Enabled = ParseOptionalBool(request.Query["enabled"])
            };
            var query = NullIfBlank(request.Query["q"]);
            var list = query is null ? toolBroker.Registry.List(filter) : toolBroker.Registry.Search(query, filter);
            return Results.Json(new ToolsResponse { Tools = list, Count = list.Count });
        });

        web.MapGet("/api/tools/history", (HttpRequest request) =>
        {
            var entries = toolBroker.GetHistory(
                NullIfBlank(request.Query["tool"]) ?? NullIfBlank(request.Query["toolId"]),
                NullIfBlank(request.Query["status"]),
                NullIfBlank(request.Query["source"]),
                NullIfBlank(request.Query["risk"]) ?? NullIfBlank(request.Query["riskLevel"]),
                NullIfBlank(request.Query["date"]),
                ParseToolLimit(request.Query["limit"], 50, 500));
            return Results.Json(new ToolHistoryResponse { Entries = entries, Count = entries.Count });
        });

        web.MapGet("/api/tools/{id}", (string id) => Results.Json(FindTool(toolBroker, id)));

        web.MapGet("/api/tools/{id}/status", (string id) =>
        {
            var descriptor = FindTool(toolBroker, id);
            var recent = toolBroker.ListRequests(null, descriptor.ToolId, null, null, null, 10);
            return Results.Json(new ToolStatusResponse
            {
                ToolId = descriptor.ToolId,
                Tool = descriptor,
                Broker = toolBroker.GetStatus(),
                RecentRequests = recent,
                RecentCount = recent.Count
            });
        });

        web.MapPost("/api/tools/{id}/execute", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ToolExecuteRequest>(context);
            var requestedSource = body?.Source?.Trim().ToUpperInvariant();
            var source = requestedSource is ToolRequestSources.Web or ToolRequestSources.Api ? requestedSource! : ToolRequestSources.Api;
            var input = new ToolRequestInput
            {
                ToolId = id,
                Parameters = body?.Parameters,
                Source = source,
                ConversationId = NullIfBlank(body?.ConversationId) ?? NullIfBlank(context.Request.Headers["X-Conversation-Id"].ToString()),
                SessionId = NullIfBlank(body?.SessionId),
                UserContext = NullIfBlank(body?.UserContext) ?? "api"
            };
            return Results.Json(await toolBroker.ExecuteAsync(input, context.RequestAborted));
        });

        web.MapGet("/api/tool-requests", (HttpRequest request) =>
        {
            var requests = toolBroker.ListRequests(
                NullIfBlank(request.Query["status"]),
                NullIfBlank(request.Query["tool"]) ?? NullIfBlank(request.Query["toolId"]),
                NullIfBlank(request.Query["source"]),
                NullIfBlank(request.Query["risk"]) ?? NullIfBlank(request.Query["riskLevel"]),
                NullIfBlank(request.Query["date"]),
                ParseToolLimit(request.Query["limit"], 100, 500));
            return Results.Json(new ToolRequestsResponse { Requests = requests, Count = requests.Count });
        });

        web.MapGet("/api/tool-requests/pending", (HttpRequest request) =>
        {
            var pending = toolBroker.ListPendingApprovals(NullIfBlank(request.Query["conversationId"]));
            return Results.Json(new ToolRequestsResponse { Requests = pending, Count = pending.Count });
        });

        web.MapGet("/api/tool-requests/{id}", (string id) =>
        {
            var record = toolBroker.GetRequest(id) ?? throw NomadException.Create(
                NomadErrorCodes.ToolRequestNotFound, ErrorCategory.Tool,
                $"Запит Tool Broker не знайдено: {id}.", ErrorSeverity.Low, true);
            return Results.Json(record);
        });

        web.MapPost("/api/tool-requests/{id}/approve", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ToolApproveRequest>(context);
            return Results.Json(await toolBroker.ApproveAsync(id, body?.Note, body?.Parameters, context.RequestAborted));
        });

        web.MapPost("/api/tool-requests/{id}/reject", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<ToolRejectRequest>(context);
            return Results.Json(await toolBroker.RejectAsync(id, body?.Note));
        });

        web.MapPost("/api/tool-requests/{id}/cancel", async (string id) =>
            Results.Json(await toolBroker.CancelAsync(id)));

        // Виконання окремого кроку плану з ToolId через Tool Broker (рівень B — лише після підтвердження).
        web.MapPost("/api/plans/{id}/steps/{step}/execute", async (string id, string step, HttpContext context) =>
            Results.Json(await planner.ExecuteStepAsync(id, step, "user", context.RequestAborted)));

        web.MapFallback(async context =>
        {
            var error = new NomadError
            {
                Code = NomadErrorCodes.ApiNotFound,
                Category = ErrorCategory.NotFound,
                Message = "Endpoint не знайдено.",
                Severity = ErrorSeverity.Low,
                Recoverable = true,
                Context = new Dictionary<string, string> { ["path"] = context.Request.Path.ToString() }
            };
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new NomadErrorEnvelope { Error = error.ToDto() });
        });
    }

    // ==================== auth ====================

    private static bool IsPublicPath(HttpContext context, string path)
    {
        if (path == "/health" || path == "/") return HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
        if (path == "/favicon.ico") return true;
        return false;
    }

    private bool IsAuthorized(HttpContext context)
    {
        var token = _app.Config.Api.AuthToken;
        if (token.Length >= 16)
        {
            var header = context.Request.Headers[TokenHeaderName].ToString();
            if (header.Length > 0 && FixedEquals(header, token)) return true;
        }

        var cookie = context.Request.Cookies[SessionCookieName];
        if (!string.IsNullOrEmpty(cookie) && FixedEquals(cookie, _sessionSecret))
        {
            var method = context.Request.Method;
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) return true;

            // Захист від CSRF для cookie-авторизації: зміни лише з того самого loopback-origin.
            var origin = context.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !IsAllowedOrigin(origin)) return false;
            var fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
            if (fetchSite.Length > 0 && fetchSite is not ("same-origin" or "none")) return false;
            return true;
        }

        return false;
    }

    private bool IsAllowedOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp) return false;
        if (uri.Port != _app.Config.Api.Port) return false;
        var host = uri.Host;
        return host is "127.0.0.1" or "localhost" or "::1" or "[::1]";
    }

    private static bool FixedEquals(string a, string b)
    {
        var ha = SHA256.HashData(Encoding.UTF8.GetBytes(a));
        var hb = SHA256.HashData(Encoding.UTF8.GetBytes(b));
        return CryptographicOperations.FixedTimeEquals(ha, hb);
    }

    // ==================== helpers ====================

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(text)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(text, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw Validation($"Некоректний JSON у запиті: {ex.Message}");
        }
    }

    private static bool IsTrue(Microsoft.Extensions.Primitives.StringValues value) =>
        value.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) || value.ToString() == "1";

    private static bool IsFalse(Microsoft.Extensions.Primitives.StringValues value) =>
        value.ToString().Equals("false", StringComparison.OrdinalIgnoreCase) || value.ToString() == "0";

    private static int ParseLimit(Microsoft.Extensions.Primitives.StringValues value, int fallback)
    {
        return int.TryParse(value.ToString(), out var parsed) ? Math.Clamp(parsed, 1, 20) : fallback;
    }

    private static int ParseToolLimit(string? value, int fallback, int max)
    {
        return int.TryParse(value, out var parsed) ? Math.Clamp(parsed, 1, max) : fallback;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool? ParseOptionalBool(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1") return true;
        if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0") return false;
        return null;
    }

    private static ToolDescriptor FindTool(ToolBrokerService broker, string id)
    {
        var descriptor = broker.Registry.List()
            .FirstOrDefault(t => string.Equals(t.ToolId, id, StringComparison.OrdinalIgnoreCase));
        return descriptor ?? throw NomadException.Create(
            NomadErrorCodes.ToolNotFound, ErrorCategory.Tool,
            $"Інструмент не знайдено: {id}.", ErrorSeverity.Low, true);
    }

    private static string DecodeHeader(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try { return Uri.UnescapeDataString(value); }
        catch { return value!; }
    }

    private static NomadException Validation(string message) =>
        NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation, message, ErrorSeverity.Low, true);

    private static NomadException TranslationError(string status, string message)
    {
        var code = status switch
        {
            TranslationOutcomeStatuses.EmptyText => NomadErrorCodes.TranslationEmptyText,
            TranslationOutcomeStatuses.TextTooLong => NomadErrorCodes.TranslationTextTooLong,
            TranslationOutcomeStatuses.UnsupportedLanguage => NomadErrorCodes.TranslationUnsupportedLanguage,
            TranslationOutcomeStatuses.UnsupportedDirection => NomadErrorCodes.TranslationUnsupportedDirection,
            TranslationOutcomeStatuses.UnsupportedFormat => NomadErrorCodes.TranslationUnsupportedFormat,
            TranslationOutcomeStatuses.AmbiguousLanguage => NomadErrorCodes.TranslationAmbiguousLanguage,
            TranslationOutcomeStatuses.Disabled => NomadErrorCodes.TranslationDisabled,
            TranslationOutcomeStatuses.EngineUnavailable => NomadErrorCodes.TranslationEngineUnavailable,
            TranslationOutcomeStatuses.Timeout => NomadErrorCodes.TranslationTimeout,
            TranslationOutcomeStatuses.Busy => NomadErrorCodes.TranslationBusy,
            _ => NomadErrorCodes.TranslationFailed
        };
        return NomadException.Create(code, ErrorCategory.Translation, message, ErrorSeverity.Low, true);
    }

    private static TaskPlanStepInput ToStepInput(PlanStepInputRequest body) => new()
    {
        Name = body.Name,
        Description = body.Description,
        ExpectedResult = body.ExpectedResult,
        DependsOn = body.DependsOn,
        RequiredCapabilities = body.RequiredCapabilities,
        PermissionLevel = body.PermissionLevel,
        ActualResult = body.ActualResult,
        Notes = body.Notes
    };

    private static NomadException TooLarge(int maxBytes) =>
        NomadException.Create(NomadErrorCodes.KbDocumentTooLarge, ErrorCategory.Resource,
            $"Документ завеликий. Максимум — {maxBytes} байт.", ErrorSeverity.Low, true);

    private static NomadException ImportError(ImportDocumentResult result)
    {
        var code = result.ErrorCode ?? NomadErrorCodes.ValidationFailed;
        var category = code switch
        {
            NomadErrorCodes.KbDocumentNotFound => ErrorCategory.NotFound,
            NomadErrorCodes.KbDocumentTooLarge => ErrorCategory.Resource,
            NomadErrorCodes.KbUnsupportedFormat or NomadErrorCodes.KbEmptyDocument or NomadErrorCodes.KbInvalidEncoding or
                NomadErrorCodes.KbInvalidDocument or NomadErrorCodes.KbScannedPdf => ErrorCategory.Knowledge,
            _ => ErrorCategory.Validation
        };
        return NomadException.Create(code, category, result.Message, ErrorSeverity.Low, true);
    }

    private static void EnsurePortFree(int port)
    {
        try
        {
            var probe = new TcpListener(IPAddress.Loopback, port);
            probe.Start();
            probe.Stop();
        }
        catch (SocketException ex)
        {
            throw PortInUse(port, ex);
        }
    }

    private static bool IsAddressInUse(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SocketException se && se.SocketErrorCode == SocketError.AddressAlreadyInUse)
                return true;
        }
        return false;
    }

    private static NomadException PortInUse(int port, Exception? inner = null) =>
        NomadException.Create(
            NomadErrorCodes.ApiPortInUse, ErrorCategory.Api,
            $"Порт {port} зайнятий іншим процесом. Зупиніть процес, який використовує 127.0.0.1:{port}, " +
            "або змініть api.port у config/nomad.json.",
            ErrorSeverity.Critical, true,
            new Dictionary<string, string> { ["port"] = port.ToString(), ["host"] = "127.0.0.1" }, inner);

    private static int MapStatusCode(NomadError error) => error.Code switch
    {
        NomadErrorCodes.ApiUnauthorized => StatusCodes.Status401Unauthorized,
        NomadErrorCodes.ApiForbidden => StatusCodes.Status403Forbidden,
        NomadErrorCodes.ApiNotFound or NomadErrorCodes.ConversationNotFound or
            NomadErrorCodes.KbDocumentNotFound or NomadErrorCodes.MemoryNotFound or
            NomadErrorCodes.MemorySuggestionNotFound => StatusCodes.Status404NotFound,
        NomadErrorCodes.MemorySuggestionAlreadyDecided or NomadErrorCodes.MemorySuggestionConflictActionRequired or
            NomadErrorCodes.MemorySuggestionDuplicate or NomadErrorCodes.MemorySuggestionConflictTargetMissing =>
            StatusCodes.Status409Conflict,
        NomadErrorCodes.MemoryProtected or NomadErrorCodes.AiInsufficientRam or
            NomadErrorCodes.AiModelStopped or NomadErrorCodes.AiRuntimeCrashed => StatusCodes.Status409Conflict,
        NomadErrorCodes.AiRuntimeNotFound or NomadErrorCodes.AiModelNotFound => StatusCodes.Status404NotFound,
        NomadErrorCodes.EmbeddingRuntimeNotFound or NomadErrorCodes.EmbeddingModelNotFound => StatusCodes.Status404NotFound,
        NomadErrorCodes.EmbeddingNotConfigured or NomadErrorCodes.EmbeddingUnavailable or NomadErrorCodes.EmbeddingIndexEmpty or
            NomadErrorCodes.EmbeddingIndexBusy or NomadErrorCodes.EmbeddingIndexIncompatible or
            NomadErrorCodes.EmbeddingModelIncompatible or NomadErrorCodes.EmbeddingInsufficientRam or
            NomadErrorCodes.EmbeddingRuntimeCrashed => StatusCodes.Status409Conflict,
        NomadErrorCodes.EmbeddingRuntimeStartFailed or NomadErrorCodes.EmbeddingModelLoadFailed or
            NomadErrorCodes.EmbeddingRequestFailed => StatusCodes.Status503ServiceUnavailable,
        NomadErrorCodes.EmbeddingInvalidMode or NomadErrorCodes.EmbeddingInvalidText => StatusCodes.Status400BadRequest,
        NomadErrorCodes.KbDocumentTooLarge => StatusCodes.Status413PayloadTooLarge,
        NomadErrorCodes.KbUnsupportedFormat => StatusCodes.Status415UnsupportedMediaType,
        NomadErrorCodes.ValidationFailed or NomadErrorCodes.MessageEmpty or NomadErrorCodes.MessageTooLong or
            NomadErrorCodes.ChatUnknownCommand or NomadErrorCodes.MemoryInvalidCategory or
            NomadErrorCodes.MemorySecretRejected or NomadErrorCodes.MemoryRefused or
            NomadErrorCodes.MemorySuggestionInvalid or NomadErrorCodes.MemorySuggestionInvalidStatus or
            NomadErrorCodes.KbEmptyDocument or NomadErrorCodes.KbInvalidEncoding or
            NomadErrorCodes.KbInvalidDocument or NomadErrorCodes.KbScannedPdf or
            NomadErrorCodes.PlanInvalid or NomadErrorCodes.PlanDependencyCycle or NomadErrorCodes.PlanDependencyMissing or
            NomadErrorCodes.PlanStepResultRequired => StatusCodes.Status400BadRequest,
        NomadErrorCodes.TranslationEmptyText or NomadErrorCodes.TranslationTextTooLong or
            NomadErrorCodes.TranslationUnsupportedLanguage or NomadErrorCodes.TranslationUnsupportedDirection or
            NomadErrorCodes.TranslationAmbiguousLanguage or NomadErrorCodes.TranslationUnsupportedFormat or
            NomadErrorCodes.TranslationDisabled => StatusCodes.Status400BadRequest,
        NomadErrorCodes.TranslationDocumentTooLarge => StatusCodes.Status413PayloadTooLarge,
        NomadErrorCodes.TranslationBusy => StatusCodes.Status429TooManyRequests,
        NomadErrorCodes.TranslationTimeout => StatusCodes.Status504GatewayTimeout,
        NomadErrorCodes.TranslationEngineUnavailable or NomadErrorCodes.TranslationProtectedFragmentLost =>
            StatusCodes.Status503ServiceUnavailable,
        NomadErrorCodes.PlanNotFound or NomadErrorCodes.PlanStepNotFound or NomadErrorCodes.PlanProposalNotFound =>
            StatusCodes.Status404NotFound,
        NomadErrorCodes.PlanConfirmationRequired => StatusCodes.Status403Forbidden,
        NomadErrorCodes.PlanInvalidStatus or NomadErrorCodes.PlanStepCompletedProtected or
            NomadErrorCodes.PlanDependencyNotCompleted or NomadErrorCodes.PlanLlmInvalid or
            NomadErrorCodes.PlanLimitReached => StatusCodes.Status409Conflict,
        NomadErrorCodes.ToolNotFound or NomadErrorCodes.ToolRequestNotFound or NomadErrorCodes.ToolFileNotFound =>
            StatusCodes.Status404NotFound,
        NomadErrorCodes.ToolPermissionDenied or NomadErrorCodes.ToolPathNotAllowed => StatusCodes.Status403Forbidden,
        NomadErrorCodes.ToolInvalidParameters or NomadErrorCodes.ToolValidationFailed or NomadErrorCodes.ToolApprovalRequired =>
            StatusCodes.Status400BadRequest,
        NomadErrorCodes.ToolResourceLimitExceeded => StatusCodes.Status413PayloadTooLarge,
        NomadErrorCodes.ToolExecutionTimeout => StatusCodes.Status504GatewayTimeout,
        NomadErrorCodes.ToolModuleDisabled or NomadErrorCodes.ToolUnavailable => StatusCodes.Status503ServiceUnavailable,
        NomadErrorCodes.ToolDuplicate or NomadErrorCodes.ToolDisabled or NomadErrorCodes.ToolApprovalRejected or
            NomadErrorCodes.ToolApprovalExpired or NomadErrorCodes.ToolApprovalInvalid or
            NomadErrorCodes.ToolFileAlreadyExists or NomadErrorCodes.ToolExecutionCancelled or
            NomadErrorCodes.ToolExecutionFailed or NomadErrorCodes.ToolInternalError => StatusCodes.Status409Conflict,
        _ => error.Category switch
        {
            ErrorCategory.NotFound => StatusCodes.Status404NotFound,
            ErrorCategory.Validation or ErrorCategory.Chat or ErrorCategory.Knowledge or ErrorCategory.Memory or ErrorCategory.Ai => StatusCodes.Status400BadRequest,
            ErrorCategory.Plan or ErrorCategory.Tool or ErrorCategory.Agent => StatusCodes.Status409Conflict,
            ErrorCategory.Security => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status500InternalServerError
        }
    };

    public async Task StopAsync()
    {
        var web = _web;
        _web = null;
        if (Runtime.Running)
            Runtime = Runtime with { Running = false };
        if (web is null) return;
        try
        {
            await web.StopAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            _app.Logger.Warn("api", $"Помилка під час зупинки API: {ex.Message}");
        }
        finally
        {
            await web.DisposeAsync();
            _app.Logger.Info("api", "Локальний API зупинено.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
