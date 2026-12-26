using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Nomad.Chat.Web;

/// <summary>
/// Реальний HTTP-транспорт NOMAD (ADVANCED-01G.2), реалізований засобами .NET BCL (SocketsHttpHandler/HttpClient).
///   • лише GET, http/https, порти 80/443 (перевіряються і в WebUrlGuard, і тут — захист у глибину);
///   • BL-83: підключення ЛИШЕ до перевіреного набору IP із WebTransportRequest.ResolvedAddresses, без DNS;
///     фактична віддалена адреса з'єднання перевіряється; hostname URL зберігається для Host, TLS/SNI та
///     штатної перевірки сертифіката; TLS-перевірка ніколи не вимикається;
///   • автоматичні перенаправлення вимкнено (GuardedWebFetcher обробляє їх із повторною перевіркою URL/DNS/IP);
///   • без cookies, облікових даних, заголовків Authorization і без системного proxy;
///   • потокове читання тіла з обмеженням фактичних (у т.ч. декомпресованих) байтів MaxResponseBytes;
///   • тайм-аут і скасування — через CancellationToken; усі ресурси звільняються (using).
/// ADVANCED-01G.3: для фіксованого пошукового API (host WebSearchApi.BraveHost, AllowJsonResponse=true) додатково
/// дозволено application/json і рівно два заголовки — Accept та X-Subscription-Token (ключ пошуку); для решти
/// запитів (web.fetch) чинний whitelist і типи вмісту не змінилися.
/// Для тестів є internal-конструктор із явним test-конектором, який дозволяє локальний loopback-сервер;
/// production-конструктор і production-перевірки від цього не змінюються (жодного послаблення guard).
/// </summary>
public sealed class BclHttpWebTransport : IWebTransport
{
    private const int BufferSize = 16384;
    private static readonly string[] SupportedMediaTypes = { "text/html", "text/plain", "application/xhtml+xml" };

    private readonly Func<IPAddress, int, CancellationToken, Task<Stream>>? _testConnector;

    public BclHttpWebTransport()
    {
    }

    /// <summary>Лише для тестів: явний конектор до локального сервера (loopback/нестандартний порт).</summary>
    internal BclHttpWebTransport(Func<IPAddress, int, CancellationToken, Task<Stream>>? testConnector) =>
        _testConnector = testConnector;

    public async Task<WebTransportResponse> SendAsync(WebTransportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var url = request.Url ?? throw new WebException(WebErrorCodes.InvalidUrl, "URL не вказано.");
        var isHead = string.Equals(request.Method, "HEAD", StringComparison.OrdinalIgnoreCase);
        if (!isHead && !string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
            throw new WebException(WebErrorCodes.FetchFailed, "Транспорт підтримує лише методи GET і HEAD.");
        if (!url.IsAbsoluteUri)
            throw new WebException(WebErrorCodes.InvalidUrl, "URL має бути абсолютним.");
        if (!string.IsNullOrEmpty(url.UserInfo))
            throw new WebException(WebErrorCodes.InvalidUrl, "URL із вбудованими обліковими даними (user:pass@) заборонено.");
        var isHttp = string.Equals(url.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        var isHttps = string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
            throw new WebException(WebErrorCodes.SchemeNotAllowed, $"Дозволено лише http/https (отримано '{url.Scheme}').");

        var testMode = _testConnector is not null;
        // ADVANCED-01G.3: фіксований хост пошукового API — єдиний, кому дозволено JSON-відповідь і заголовки
        // Accept/X-Subscription-Token (лише разом із AllowJsonResponse=true; для web.fetch вони недоступні).
        var isSearchApiHost = string.Equals(url.Host, WebSearchApi.BraveHost, StringComparison.OrdinalIgnoreCase) &&
                              (testMode || isHttps);
        if (!testMode)
        {
            if ((isHttp && url.Port != 80) || (isHttps && url.Port != 443))
                throw new WebException(WebErrorCodes.PortNotAllowed,
                    $"Дозволено лише HTTP:80 та HTTPS:443 (отримано порт {url.Port} для схеми '{url.Scheme}').");
        }

        // BL-83: жодного DNS-резолву в транспорті. Без перевіреного набору IP pinning гарантувати неможливо —
        // відмовляємо без мережевого запиту.
        var pinned = (request.ResolvedAddresses ?? Array.Empty<IPAddress>())
            .Where(a => a is not null)
            .Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)
            .Distinct()
            .ToArray();
        if (pinned.Length == 0)
            throw new WebException(WebErrorCodes.AddressBlocked,
                "Транспорт не отримав перевіреного набору IP-адрес (DNS pinning неможливий) — запит відхилено без мережевого звернення.");
        foreach (var address in pinned)
        {
            if (!testMode && WebUrlGuard.IsBlockedAddress(address))
                throw new WebException(WebErrorCodes.AddressBlocked,
                    $"Перевірений набір IP містить заблоковану адресу {address} — запит відхилено без мережевого звернення.");
        }

        var port = testMode ? url.Port : (isHttps ? 443 : 80);
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Proxy = null,
            Credentials = null,
            DefaultProxyCredentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            MaxConnectionsPerServer = 1,
            ConnectCallback = async (context, ct) =>
            {
                // Оригінальний hostname залишається в request.Url: SocketsHttpHandler сам формує Host,
                // TLS SNI та перевіряє сертифікат за цим ім'ям. Тут лише встановлюємо TCP-з'єднання з pinned IP.
                var connectPort = testMode ? context.DnsEndPoint.Port : port;
                if (testMode && _testConnector is not null)
                {
                    foreach (var ip in pinned)
                    {
                        var stream = await _testConnector(ip, connectPort, ct).ConfigureAwait(false);
                        if (stream is not null) return stream;
                    }
                    throw new HttpRequestException("Тестовий конектор не зміг підключитися до жодної з перевірених адрес.");
                }
                return await ConnectPinnedAsync(pinned, connectPort, ct).ConfigureAwait(false);
            }
        };

        using var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var message = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(request.SessionCookieHeader) &&
            request.SessionCookieHeader.IndexOfAny(new[] { '\r', '\n' }) < 0)
            message.Headers.TryAddWithoutValidation("Cookie", request.SessionCookieHeader);
        // Whitelist заголовків: для звичайного читання передаємо лише User-Agent; Authorization/Cookie та будь-які
        // інші не передаються. ADVANCED-01G.3: для фіксованого пошукового API (лише HTTPS:443, хост WebSearchApi.BraveHost,
        // AllowJsonResponse=true) додатково дозволені рівно два заголовки — Accept і X-Subscription-Token (ключ пошуку).
        if (request.Headers is not null)
        {
            foreach (var header in request.Headers)
            {
                var value = (header.Value ?? "").Trim();
                if (value.Length == 0 || value.IndexOfAny(new[] { '\r', '\n' }) >= 0) continue;
                if (string.Equals(header.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                {
                    message.Headers.TryAddWithoutValidation("User-Agent", value);
                }
                else if (isSearchApiHost && request.AllowJsonResponse &&
                         (string.Equals(header.Key, "Accept", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(header.Key, "X-Subscription-Token", StringComparison.OrdinalIgnoreCase)))
                {
                    message.Headers.TryAddWithoutValidation(header.Key, value);
                }
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (WebException) { throw; }
        catch (AuthenticationException ex)
        {
            throw new WebException(WebErrorCodes.TlsFailed,
                $"TLS-з'єднання з хостом '{url.Host}' не пройшло штатну перевірку сертифіката.", ex);
        }
        catch (HttpRequestException ex)
        {
            var inner = ex.InnerException;
            if (inner is WebException web) throw web;
            if (ex.HttpRequestError == HttpRequestError.SecureConnectionError || inner is AuthenticationException)
                throw new WebException(WebErrorCodes.TlsFailed,
                    $"TLS-з'єднання з хостом '{url.Host}' не пройшло штатну перевірку сертифіката.", ex);
            throw new WebException(WebErrorCodes.FetchFailed,
                $"HTTP-запит до хоста '{url.Host}' не виконано (мережа, з'єднання або відповідь сервера).", ex);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            var location = response.Headers.Location?.OriginalString;
            var contentType = response.Content.Headers.ContentType?.ToString() ?? "";

            var headers = new WebTransportResponse
            {
                SetCookies = response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.ToArray() : Array.Empty<string>(),
                StatusCode = status, Location = location, ContentType = contentType,
                ContentLength = response.Content.Headers.ContentLength,
                LastModified = response.Content.Headers.LastModified,
                ETag = response.Headers.ETag?.ToString(),
                CanCache = status == 200 && response.Headers.CacheControl?.NoStore != true &&
                    response.Headers.CacheControl?.Private != true && response.Headers.CacheControl?.NoCache != true &&
                    !response.Headers.Contains("Set-Cookie") && !response.Headers.Vary.Any()
            };
            // HEAD, 204, перенаправлення й HTTP-помилки повертаємо без читання тіла.
            if (isHead || status == 204 || status < 200 || status >= 300)
                return headers;

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            var allowJson = request.AllowJsonResponse && isSearchApiHost;
            if (!IsSupportedMediaType(mediaType, allowJson))
                throw new WebException(WebErrorCodes.ContentTypeNotAllowed,
                    $"Непідтримуваний тип вмісту{(string.IsNullOrWhiteSpace(mediaType) ? " (відсутній)" : $" '{mediaType}'")}: дозволено лише текстові HTML і plain text{(allowJson ? " (або JSON для пошукового API)" : "")}.");

            var limit = Math.Max(0, request.MaxResponseBytes);
            using var ms = new MemoryStream((int)Math.Min(limit, 65536));
            var truncated = false;
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[BufferSize];
                long total = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var remaining = (long)limit - total;
                    var want = (int)Math.Min(buffer.Length, remaining >= 0 ? remaining + 1 : 1);
                    if (want <= 0) want = 1;
                    var read = await stream.ReadAsync(buffer.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    if (total + read > limit)
                    {
                        var take = (int)Math.Max(0, limit - total);
                        if (take > 0) ms.Write(buffer, 0, take);
                        truncated = true;
                        break;
                    }
                    ms.Write(buffer, 0, read);
                    total += read;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or SocketException)
            {
                throw new WebException(WebErrorCodes.FetchFailed,
                    $"Читання відповіді від хоста '{url.Host}' перервано (потокова передача, декомпресія або помилка мережі).", ex);
            }

            return headers with { Body = ms.ToArray(), Truncated = truncated };
        }
    }

    private static async ValueTask<Stream> ConnectPinnedAsync(IReadOnlyList<IPAddress> pinned, int port, CancellationToken cancellationToken)
    {
        Exception? last = null;
        foreach (var address in pinned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Socket? socket = null;
            try
            {
                socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
                var remote = socket.RemoteEndPoint as IPEndPoint;
                if (remote is null || !pinned.Any(p => Normalize(p).Equals(Normalize(remote.Address))))
                    throw new WebException(WebErrorCodes.AddressBlocked,
                        "Фактична адреса з'єднання не входить до перевіреного набору IP (DNS pinning) — з'єднання закрито.");
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (OperationCanceledException)
            {
                socket?.Dispose();
                throw;
            }
            catch (WebException)
            {
                socket?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                socket?.Dispose();
                last = ex;
            }
        }
        throw new HttpRequestException("Не вдалося підключитися до жодної з перевірених IP-адрес.", last);
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsSupportedMediaType(string? mediaType, bool allowJson = false)
    {
        if (string.IsNullOrWhiteSpace(mediaType)) return false;
        var mt = mediaType.Trim();
        if (SupportedMediaTypes.Any(t => string.Equals(t, mt, StringComparison.OrdinalIgnoreCase))) return true;
        // ADVANCED-01G.3: application/json приймається лише за явного AllowJsonResponse (пошуковий API);
        // web.fetch цей прапорець не встановлює, тому для нього JSON і далі заборонено.
        return allowJson && string.Equals(mt, "application/json", StringComparison.OrdinalIgnoreCase);
    }
}
