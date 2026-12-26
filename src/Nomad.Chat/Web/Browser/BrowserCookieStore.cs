using System.Net;

namespace Nomad.Chat.Web.Browser;

// Values stay in memory and never appear in the public cookie snapshot.
public sealed record BrowserCookieInfo(string Name, string Domain, string Path, bool Secure,
    bool HttpOnly, string SameSite, DateTimeOffset? Expires);

public sealed class BrowserCookieStore
{
    private sealed record Entry(CookieContainer Jar, Cookie Cookie, string Origin, string SameSite);
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private bool _closed;

    public void Receive(Uri origin, IEnumerable<string> headers)
    {
        if (origin.Scheme is not ("http" or "https")) return;
        lock (_sync)
        {
            if (_closed) return;
            foreach (var header in headers.Take(32))
            {
                if (string.IsNullOrEmpty(header) || header.Length > 4096 || header.IndexOfAny(['\r', '\n']) >= 0) continue;
                var parts = header.Split(';', StringSplitOptions.TrimEntries);
                var attrs = parts.Skip(1).Select(p => p.Split('=', 2, StringSplitOptions.TrimEntries))
                    .Where(p => p.Length > 0).GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Length > 1 ? g.First()[1] : "", StringComparer.OrdinalIgnoreCase);
                // Host-only scope avoids accepting public suffixes without a bundled public suffix list.
                if (attrs.TryGetValue("domain", out var domain) &&
                    !domain.TrimStart('.').Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase)) continue;
                var sameSite = attrs.GetValueOrDefault("samesite")?.ToLowerInvariant() switch
                { "strict" => "Strict", "none" => "None", _ => "Lax" };
                var secure = attrs.ContainsKey("secure");
                var name = parts[0].Split('=', 2)[0].Trim();
                if ((secure && origin.Scheme != "https") || (sameSite == "None" && !secure) ||
                    (name.StartsWith("__Secure-", StringComparison.Ordinal) && !secure) ||
                    (name.StartsWith("__Host-", StringComparison.Ordinal) &&
                     (!secure || attrs.ContainsKey("domain") || attrs.GetValueOrDefault("path") != "/"))) continue;
                try
                {
                    var path = attrs.GetValueOrDefault("path");
                    if (string.IsNullOrEmpty(path) || !path.StartsWith('/'))
                    {
                        var slash = origin.AbsolutePath.LastIndexOf('/');
                        path = slash > 0 ? origin.AbsolutePath[..slash] : "/";
                    }
                    var expectedKey = origin.IdnHost.ToLowerInvariant() + "\n" + path + "\n" + name;
                    if (origin.Scheme != "https" && _entries.TryGetValue(expectedKey, out var old) && old.Cookie.Secure) continue;
                    var expired = attrs.TryGetValue("max-age", out var age)
                        ? long.TryParse(age, out var seconds) && seconds <= 0
                        : attrs.TryGetValue("expires", out var expires) && DateTimeOffset.TryParse(expires,
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal,
                            out var end) && end <= DateTimeOffset.UtcNow;
                    if (expired) { _entries.Remove(expectedKey); continue; }
                    var jar = new CookieContainer();
                    jar.SetCookies(origin, header);
                    var cookie = jar.GetAllCookies().Cast<Cookie>().FirstOrDefault();
                    if (cookie is null) continue;
                    var key = origin.IdnHost.ToLowerInvariant() + "\n" + cookie.Path + "\n" + cookie.Name;
                    if (cookie.Expired) { _entries.Remove(key); continue; }
                    if (_entries.Count < 100 || _entries.ContainsKey(key))
                        _entries[key] = new Entry(jar, cookie, origin.IdnHost.ToLowerInvariant(), sameSite);
                }
                catch (CookieException) { }
            }
            RemoveExpired();
        }
    }

    internal string? HeaderFor(Uri target, Uri initiator)
    {
        lock (_sync)
        {
            RemoveExpired();
            var sameSite = target.Scheme == initiator.Scheme &&
                           target.IdnHost.Equals(initiator.IdnHost, StringComparison.OrdinalIgnoreCase);
            var values = _entries.Values
                .Where(e => e.Origin.Equals(target.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                            (e.SameSite != "Strict" || sameSite))
                .Select(e => e.Jar.GetCookieHeader(target)).Where(v => v.Length > 0);
            var header = string.Join("; ", values);
            return header.Length == 0 ? null : header;
        }
    }

    public IReadOnlyList<BrowserCookieInfo> GetCookies()
    {
        lock (_sync)
        {
            RemoveExpired();
            return _entries.Values.Select(e => new BrowserCookieInfo(e.Cookie.Name, e.Origin, e.Cookie.Path,
                e.Cookie.Secure, e.Cookie.HttpOnly, e.SameSite,
                e.Cookie.Expires == DateTime.MinValue ? null : new DateTimeOffset(e.Cookie.Expires.ToUniversalTime()))).ToArray();
        }
    }

    public void ClearCookies() { lock (_sync) _entries.Clear(); }
    internal void Close() { lock (_sync) { _closed = true; _entries.Clear(); } }
    private void RemoveExpired()
    {
        foreach (var key in _entries.Where(e => e.Value.Cookie.Expired).Select(e => e.Key).ToArray()) _entries.Remove(key);
    }
}
