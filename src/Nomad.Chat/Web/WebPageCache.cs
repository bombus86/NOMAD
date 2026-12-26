using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nomad.Core.Configuration;

namespace Nomad.Chat.Web;

/// <summary>Кеш очищених публічних GET-відповідей. Ключі не містять query або fragment.</summary>
public sealed class WebPageCache
{
    private sealed record Entry(string Key, DateTimeOffset ExpiresAt, WebFetchResult Page);
    private readonly string _directory;
    private readonly WebConfig _config;
    private readonly long _reserve;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, long> _freeBytes;
    private readonly object _sync = new();

    public WebPageCache(string root, WebConfig config, int reserveGiB, Func<DateTimeOffset>? clock = null,
        Func<string, long>? freeBytes = null)
    {
        _directory = Path.Combine(Path.GetFullPath(root), "cache", "browser");
        _config = config;
        _reserve = Math.Max(0, reserveGiB) * 1024L * 1024 * 1024;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _freeBytes = freeBytes ?? (path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace);
    }

    public static string? Key(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.UserInfo.Length != 0 || uri.Query.Length != 0) return null;
        try
        {
            var safe = WebUrlGuard.ParseAndCheckStatic(uri.AbsoluteUri);
            return new UriBuilder(safe) { Fragment = "" }.Uri.AbsoluteUri;
        }
        catch (WebException) { return null; }
    }

    private string FileFor(string key) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + ".json");

    public WebFetchResult? Read(Uri uri, bool allowStale)
    {
        var key = Key(uri);
        if (key is null) return null;
        lock (_sync)
        {
            var file = FileFor(key);
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > _config.BrowserCacheMaxEntryBytes) return null;
                var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(file));
                if (entry is null || entry.Key != key || Key(new Uri(entry.Page.FinalUrl)) is null) return null;
                var stale = _clock().ToUniversalTime() >= entry.ExpiresAt;
                if (stale && !allowStale) return null;
                // LastWriteTime використовується лише для LRU. TTL зберігається в записі.
                try { File.SetLastWriteTimeUtc(file, _clock().UtcDateTime); } catch (IOException) { }
                return entry.Page with { Url = uri.AbsoluteUri, CacheHit = true, Stale = stale, CacheExpiresAt = entry.ExpiresAt };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or UriFormatException or ArgumentException)
            { return null; }
        }
    }

    public bool Write(Uri uri, WebFetchResult page)
    {
        var key = Key(uri);
        if (key is null || !page.CanCache || !page.RealFetch || page.IsMock || page.StatusCode != 200 ||
            !Uri.TryCreate(page.FinalUrl, UriKind.Absolute, out var final) || Key(final) is null) return false;
        // Посилання з query та фрагментами не зберігаються на диску.
        var links = page.Links.Where(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) && Key(u) is not null)
            .Select(l => l with { SourceUrl = l.Url.Split('#')[0], Url = l.Url.Split('#')[0] }).ToArray();
        var canonical = page.Metadata.CanonicalUrl;
        if (canonical is not null && (!Uri.TryCreate(canonical, UriKind.Absolute, out var c) || Key(c) is null)) canonical = null;
        var graph = page.Metadata.OpenGraph.Where(p => !p.Value.Contains('?') && !p.Value.Contains('#'))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var clean = page with { Url = key, FinalUrl = Key(final)!, Links = links, CacheHit = false, Stale = false,
            Elements = page.Elements.Select(e => e with { Href = e.Href is not null &&
                Uri.TryCreate(e.Href, UriKind.Absolute, out var h) && Key(h) is not null ? Key(h) : null }).ToArray(),
            Metadata = page.Metadata with { CanonicalUrl = canonical, OpenGraph = graph } };
        var expires = _clock().ToUniversalTime().AddMinutes(_config.BrowserCacheTtlMinutes);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Entry(key, expires, clean));
        if (bytes.Length > _config.BrowserCacheMaxEntryBytes || bytes.Length > _config.BrowserCacheMaxBytes) return false;
        lock (_sync)
        {
            string? temp = null;
            try
            {
                if (_freeBytes(_directory) < _reserve + bytes.Length) return false;
                Directory.CreateDirectory(_directory);
                var destination = FileFor(key);
                var files = new DirectoryInfo(_directory).GetFiles("*.json")
                    .Where(f => f.FullName != destination).OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
                long total = files.Sum(f => f.Length);
                foreach (var file in files)
                {
                    if (total + bytes.Length <= _config.BrowserCacheMaxBytes) break;
                    var length = file.Length;
                    file.Delete();
                    total -= length;
                }
                temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, destination, true);
                File.SetLastWriteTimeUtc(destination, _clock().UtcDateTime);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { return false; }
            finally { if (temp is not null) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    public void Remove(Uri uri)
    {
        var key = Key(uri);
        if (key is null) return;
        lock (_sync) { try { File.Delete(FileFor(key)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public int Clear(bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Потрібне підтвердження очищення кешу.");
        lock (_sync)
        {
            if (!Directory.Exists(_directory)) return 0;
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Length != 64 || !name.All(Uri.IsHexDigit)) continue;
                File.Delete(file);
                count++;
            }
            return count;
        }
    }
}

public sealed record WebNavigationEntry(string Url, string Title, DateTimeOffset Time, string Outcome);

/// <summary>Історія поточної сесії. Повернення використовує збережені результати.</summary>
public sealed class WebNavigationHistory
{
    private readonly object _sync = new();
    private readonly List<(WebNavigationEntry Entry, WebFetchResult Page)> _pages = new();
    private readonly List<WebNavigationEntry> _events = new();
    private int _position = -1;
    public IReadOnlyList<WebNavigationEntry> Entries { get { lock (_sync) return _events.ToArray(); } }
    public WebFetchResult? Current { get { lock (_sync) return _position < 0 ? null : _pages[_position].Page; } }
    public void Record(WebFetchResult page, DateTimeOffset time)
    {
        lock (_sync)
        {
            if (_position + 1 < _pages.Count) _pages.RemoveRange(_position + 1, _pages.Count - _position - 1);
            var entry = new WebNavigationEntry(page.FinalUrl, page.Title, time, "PASS");
            _pages.Add((entry, page));
            if (_pages.Count > 50) _pages.RemoveAt(0);
            _position = _pages.Count - 1;
            AddEvent(entry);
        }
    }
    public void Failed(string url, string code, DateTimeOffset time)
    {
        lock (_sync) AddEvent(new(url, "", time, code));
    }
    private void AddEvent(WebNavigationEntry entry)
    {
        _events.Add(entry);
        if (_events.Count > 50) _events.RemoveAt(0);
    }
    public WebFetchResult Move(int delta)
    {
        lock (_sync)
        {
            var next = _position + delta;
            if (_position < 0 || next < 0 || next >= _pages.Count)
                throw new WebException(WebErrorCodes.InvalidUrl, "У цьому напрямку немає сторінки в історії.");
            _position = next;
            return _pages[_position].Page;
        }
    }
    public void Clear() { lock (_sync) { _pages.Clear(); _events.Clear(); _position = -1; } }
}
