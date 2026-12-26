using System.Net.Http;
using System.Text;
using System.Text.Json;
using Nomad.Api;
using Nomad.Chat;
using Nomad.Core.Errors;

namespace Nomad.Cli;

/// <summary>
/// Тонкий HTTP-клієнт CLI до локального API NOMAD. Уся логіка чату живе на сервері;
/// CLI лише надсилає запити з токеном X-Nomad-Token і відображає відповіді.
/// </summary>
internal sealed class CliApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _http;
    private readonly string _token;

    public CliApiClient(string baseUrl, string? token)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl, UriKind.Absolute),
            // Локальна LLM (AI-LOCAL-01) може відповідати десятки секунд: завантаження моделі
            // на CPU та генерація не мають обриватися коротким клієнтським таймаутом.
            Timeout = TimeSpan.FromMinutes(5)
        };
        _token = (token ?? "").Trim();
        if (_token.Length > 0)
            _http.DefaultRequestHeaders.Add("X-Nomad-Token", _token);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Nomad-Source", "cli");
    }

    public async Task<SystemStatusResponse> GetStatusAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("/status", ct);
        return await ReadAsync<SystemStatusResponse>(response, "/status", ct);
    }

    public async Task<ChatSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("/api/settings", ct);
        return await ReadAsync<ChatSettings>(response, "/api/settings", ct);
    }

    public async Task<SendMessageResult> SendMessageAsync(string? conversationId, string text,
        string? clientMessageId = null, CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(conversationId)
            ? "/api/messages"
            : $"/api/conversations/{Uri.EscapeDataString(conversationId!)}/messages";
        var payload = JsonSerializer.Serialize(new SendMessageRequest
        {
            ConversationId = string.IsNullOrWhiteSpace(conversationId) ? null : conversationId,
            Text = text,
            ClientMessageId = clientMessageId
        }, JsonOptions);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(path, content, ct);
        return await ReadAsync<SendMessageResult>(response, path, ct);
    }

    public async Task<ImportDocumentResult> UploadAsync(string filename, byte[] content, string? title = null,
        string? origin = null, string? language = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/upload");
        var body = new ByteArrayContent(content);
        // Тип вмісту не впливає на вибір формату: формат визначається за розширенням X-Filename.
        body.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
        request.Content = body;
        request.Headers.TryAddWithoutValidation("X-Filename", Uri.EscapeDataString(filename));
        if (!string.IsNullOrEmpty(title)) request.Headers.TryAddWithoutValidation("X-Title", Uri.EscapeDataString(title!));
        if (!string.IsNullOrEmpty(origin)) request.Headers.TryAddWithoutValidation("X-Origin", origin!);
        if (!string.IsNullOrEmpty(language)) request.Headers.TryAddWithoutValidation("X-Language", language!);
        using var response = await _http.SendAsync(request, ct);
        return await ReadAsync<ImportDocumentResult>(response, "/api/knowledge/upload", ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, string path, CancellationToken ct)
    {
        var json = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            NomadErrorDto? dto = null;
            try
            {
                dto = JsonSerializer.Deserialize<NomadErrorEnvelope>(json, JsonOptions)?.Error;
            }
            catch
            {
                // Відповідь не у форматі NOMAD — використаємо загальну помилку API.
            }

            throw new NomadException(new NomadError
            {
                Code = string.IsNullOrWhiteSpace(dto?.Code) ? NomadErrorCodes.ApiInternalError : dto!.Code,
                Category = Enum.TryParse<ErrorCategory>(dto?.Category, true, out var category) ? category : ErrorCategory.Api,
                Message = string.IsNullOrWhiteSpace(dto?.Message)
                    ? $"Локальний API повернув HTTP {(int)response.StatusCode} на {path}."
                    : dto!.Message,
                Severity = ErrorSeverity.Medium,
                Recoverable = dto?.Recoverable ?? true,
                Context = dto?.Context ?? new Dictionary<string, string>()
            });
        }

        var result = JsonSerializer.Deserialize<T>(json, JsonOptions);
        if (result is null)
        {
            throw NomadException.Create(
                NomadErrorCodes.ApiStartFailed, ErrorCategory.Api,
                $"Локальний API повернув порожню відповідь на {path}.",
                ErrorSeverity.High, true);
        }
        return result;
    }

    public void Dispose() => _http.Dispose();
}
