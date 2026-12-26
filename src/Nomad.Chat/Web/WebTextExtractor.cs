using System.Net;
using System.Text;

namespace Nomad.Chat.Web;

public sealed record WebExtractionResult(
    string Title, string Text, IReadOnlyList<WebPageLink> Links,
    IReadOnlyList<WebPageHeading> Headings, WebPageMetadata Metadata, bool Truncated)
{
    public IReadOnlyList<Browser.BrowserElement> Elements { get; init; } = Array.Empty<Browser.BrowserElement>();
    public IReadOnlyList<Browser.BrowserDomNode> Dom { get; init; } = Array.Empty<Browser.BrowserDomNode>();
}

/// <summary>Обмежений статичний аналіз HTML. Не виконує код і не звертається до мережі.</summary>
public static class WebTextExtractor
{
    private const int MaxInput = 16 * 1024 * 1024;
    private const int MaxTag = 8192;
    private const int MaxDepth = 128;
    private const int MaxLinks = 200;
    private const int MaxHeadings = 200;
    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
        { "p", "div", "section", "article", "header", "footer", "main", "aside", "nav", "blockquote",
          "pre", "ul", "ol", "li", "table", "tr", "dl", "dt", "dd", "figure", "figcaption", "hr",
          "h1", "h2", "h3", "h4", "h5", "h6" };
    private static readonly HashSet<string> HiddenTags = new(StringComparer.OrdinalIgnoreCase)
        { "script", "style", "noscript", "template", "iframe", "svg", "canvas", "object" };

    public static (string Title, string Text) Extract(string? body, string? contentType)
    {
        var result = ExtractPage(body, contentType, null, 100_000);
        return (result.Title, result.Text);
    }

    public static WebExtractionResult ExtractPage(string? body, string? contentType, Uri? finalUrl, int maxTextChars = 100_000)
    {
        var raw = body ?? "";
        var limit = maxTextChars > 0 ? Math.Min(maxTextChars, 100_000) : 100_000;
        var truncated = raw.Length > MaxInput;
        if (truncated) raw = raw[..MaxInput];
        var html = contentType?.Contains("html", StringComparison.OrdinalIgnoreCase) == true ||
                   (string.IsNullOrWhiteSpace(contentType) && raw.TrimStart().StartsWith('<'));
        if (!html)
        {
            var plain = raw.Trim();
            if (plain.Length > limit) { plain = Cut(plain, limit); truncated = true; }
            return new("", plain, Array.Empty<WebPageLink>(), Array.Empty<WebPageHeading>(), new(), truncated);
        }

        var writer = new TextBuffer(limit);
        var links = new List<WebPageLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var headings = new List<WebPageHeading>();
        var elements = new List<Browser.BrowserElement>();
        var dom = new List<Browser.BrowserDomNode>();
        var domText = new List<StringBuilder>();
        var stack = new List<Frame>();
        var graph = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string title = "", description = "";
        string? language = null, author = null, published = null, canonical = null;
        bool sawScript = false, sawNoScript = false;
        int cellCount = 0;

        void CloseFrom(int index)
        {
            for (var n = stack.Count - 1; n >= index; n--)
            {
                var frame = stack[n];
                if (frame.Capture is not null && !frame.Hidden && !frame.Head)
                {
                    var label = Normalize(frame.Capture.ToString());
                    if (frame.Name == "a" && frame.Attributes.TryGetValue("href", out var href) &&
                        Resolve(finalUrl, href, out var target) && !seen.Contains(target!.AbsoluteUri))
                    {
                        if (links.Count < MaxLinks)
                        {
                            seen.Add(target.AbsoluteUri);
                            links.Add(new WebPageLink(label, target.AbsoluteUri)
                            {
                                SourceUrl = href,
                                IsInternal = finalUrl is not null &&
                                    string.Equals(finalUrl.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(finalUrl.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                                    finalUrl.Port == target.Port
                            });
                        }
                        else truncated = true;
                    }
                    if (frame.Name.Length == 2 && frame.Name[0] == 'h' && frame.Name[1] is >= '1' and <= '6' && label.Length > 0)
                    {
                        if (headings.Count < MaxHeadings) headings.Add(new(frame.Name[1] - '0', label));
                        else truncated = true;
                    }
                }
            }
            stack.RemoveRange(index, stack.Count - index);
        }

        void AddText(string text)
        {
            if (stack.Count > 0 && (stack[^1].Hidden || stack[^1].Head)) return;
            var decoded = WebUtility.HtmlDecode(text);
            writer.Add(decoded);
            if (stack.Count > 0 && stack[^1].DomIndex is int di && domText[di].Length < 1024)
                domText[di].Append(decoded.AsSpan(0, Math.Min(decoded.Length, 1024 - domText[di].Length)));
            foreach (var frame in stack)
                if (frame.Capture is not null && frame.Capture.Length < 1024)
                    frame.Capture.Append(decoded.AsSpan(0, Math.Min(decoded.Length, 1024 - frame.Capture.Length)));
        }

        for (var pos = 0; pos < raw.Length;)
        {
            if (raw[pos] != '<')
            {
                var end = raw.IndexOf('<', pos);
                if (end < 0) end = raw.Length;
                AddText(raw[pos..end]);
                pos = end;
                continue;
            }
            if (raw.AsSpan(pos).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = raw.IndexOf("-->", pos + 4, StringComparison.Ordinal);
                if (end < 0) { truncated = true; break; }
                pos = end + 3;
                continue;
            }
            if (pos + 1 >= raw.Length || !(char.IsAsciiLetter(raw[pos + 1]) || raw[pos + 1] is '/' or '!' or '?'))
            {
                AddText("<");
                pos++;
                continue;
            }
            var tagEnd = FindTagEnd(raw, pos + 1);
            if (tagEnd < 0) { truncated = true; break; }
            var tag = raw[(pos + 1)..tagEnd];
            pos = tagEnd + 1;
            if (tag.Length == 0 || tag[0] is '!' or '?') continue;
            var closing = tag[0] == '/';
            var cursor = closing ? 1 : 0;
            var start = cursor;
            while (cursor < tag.Length && (char.IsAsciiLetterOrDigit(tag[cursor]) || tag[cursor] is '-' or ':' or '_')) cursor++;
            if (cursor == start) continue;
            var name = tag[start..cursor].ToLowerInvariant();
            if (closing)
            {
                var index = stack.FindLastIndex(f => f.Name == name);
                if (index >= 0)
                {
                    CloseFrom(index);
                    if (!HiddenTags.Contains(name) && Blocks.Contains(name)) writer.Break(name == "li" || name == "tr" ? 1 : 2);
                }
                continue;
            }

            var attrs = ReadAttributes(tag, cursor);
            if (name == "body" || (Blocks.Contains(name) && name != "head"))
            {
                var headIndex = stack.FindLastIndex(f => f.Name == "head");
                if (headIndex >= 0) CloseFrom(headIndex);
            }
            var parentHidden = stack.Count > 0 && stack[^1].Hidden;
            var inHead = name == "head" || (stack.Count > 0 && stack[^1].Head);
            if (!parentHidden)
            {
                if (name == "html" && attrs.TryGetValue("lang", out var lang)) language = Limited(lang);
                if (name == "meta")
                {
                    var key = attrs.GetValueOrDefault("property") ?? attrs.GetValueOrDefault("name") ?? "";
                    var value = Limited(attrs.GetValueOrDefault("content") ?? "");
                    if (key.Equals("description", StringComparison.OrdinalIgnoreCase)) description = value;
                    else if (key.Equals("author", StringComparison.OrdinalIgnoreCase)) author = value;
                    else if (key.Equals("article:published_time", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("date", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("datePublished", StringComparison.OrdinalIgnoreCase)) published = value;
                    if (key.StartsWith("og:", StringComparison.OrdinalIgnoreCase) && key.Length <= 80 && graph.Count < 32)
                        graph.TryAdd(key.ToLowerInvariant(), value);
                    if (description.Length == 0 && key.Equals("og:description", StringComparison.OrdinalIgnoreCase)) description = value;
                }
                if (name == "link" && (attrs.GetValueOrDefault("rel") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Contains("canonical", StringComparer.OrdinalIgnoreCase) &&
                    attrs.TryGetValue("href", out var canonicalHref) && Resolve(finalUrl, canonicalHref, out var canonicalUri))
                    canonical = canonicalUri!.AbsoluteUri;
                if (name == "title")
                {
                    var end = FindRawClose(raw, pos, name);
                    if (end < 0) { truncated = true; break; }
                    if (title.Length == 0) title = Limited(Normalize(WebUtility.HtmlDecode(raw[pos..end])));
                    pos = end;
                    continue;
                }
            }
            if (name is "script" or "style")
            {
                sawScript |= name == "script";
                var end = FindRawClose(raw, pos, name);
                if (end < 0) { truncated = true; break; }
                pos = end;
                continue;
            }
            if (name == "noscript") sawNoScript = true;
            var hidden = parentHidden || HiddenTags.Contains(name) || IsHidden(attrs);
            int? nodeIndex = null;
            if (!hidden && !inHead)
            {
                if (dom.Count < 500)
                {
                    nodeIndex = dom.Count;
                    var parent = stack.Count == 0 ? null : stack[^1].DomIndex;
                    dom.Add(new Browser.BrowserDomNode(dom.Count, parent, name, Limited(attrs.GetValueOrDefault("id") ?? ""), ""));
                    domText.Add(new StringBuilder());
                }
                if (elements.Count < 200 && (name is "a" or "button" or "input" or "select" or "textarea" or "form" or "label" or "h1" or "h2" or "h3"))
                    elements.Add(new Browser.BrowserElement(name, Limited(attrs.GetValueOrDefault("id") ?? ""),
                        Limited(attrs.GetValueOrDefault("name") ?? ""), Limited(attrs.GetValueOrDefault("type") ?? ""),
                        name == "a" && Resolve(finalUrl, attrs.GetValueOrDefault("href") ?? "", out var elementUrl)
                            ? elementUrl?.AbsoluteUri : null));
                if (name == "a" || name == "li" || name == "p")
                {
                    var existing = stack.FindLastIndex(f => f.Name == name);
                    if (existing >= 0 && (name != "li" || !stack.Skip(existing + 1).Any(f => f.Name is "ul" or "ol")))
                        CloseFrom(existing);
                }
                if (Blocks.Contains(name)) writer.Break(name is "li" or "tr" ? 1 : 2);
                if (name == "br") writer.Break(1);
                if (name == "li") writer.Add("• ");
                if (name == "tr") cellCount = 0;
                if (name is "td" or "th" && cellCount++ > 0) writer.Add(" | ");
            }
            if (VoidTags.Contains(name)) continue;
            if (stack.Count >= MaxDepth) { truncated = true; break; }
            var capture = !hidden && !inHead && (name == "a" ||
                (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6'));
            stack.Add(new(name, hidden, inHead, attrs, capture ? new StringBuilder() : null) { DomIndex = nodeIndex });
        }
        if (stack.Count > 0) CloseFrom(0);
        var textResult = writer.ToString();
        return new(title, textResult, links, headings,
            new WebPageMetadata
            {
                Description = description, Language = language, Author = author, Published = published,
                CanonicalUrl = canonical, OpenGraph = graph,
                RequiresJavaScript = sawScript && (textResult.Length == 0 || (sawNoScript && textResult.Length < 80))
            }, truncated || writer.Truncated) { Elements = elements,
                Dom = dom.Select((n, i) => n with { Text = Normalize(domText[i].ToString()) }).ToArray() };
    }

    private sealed record Frame(string Name, bool Hidden, bool Head, Dictionary<string, string> Attributes, StringBuilder? Capture)
    {
        public int? DomIndex { get; init; }
    }

    private static int FindTagEnd(string raw, int pos)
    {
        char quote = '\0';
        var stop = Math.Min(raw.Length, pos + MaxTag);
        for (var i = pos; i < stop; i++)
        {
            var c = raw[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '>') return i;
        }
        return -1;
    }

    private static int FindRawClose(string raw, int pos, string name)
    {
        var needle = "</" + name;
        while (pos < raw.Length)
        {
            var found = raw.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return -1;
            var after = found + needle.Length;
            if (after < raw.Length && (char.IsWhiteSpace(raw[after]) || raw[after] == '>')) return found;
            pos = after;
        }
        return -1;
    }

    private static Dictionary<string, string> ReadAttributes(string tag, int pos)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (pos < tag.Length && attrs.Count < 64)
        {
            while (pos < tag.Length && (char.IsWhiteSpace(tag[pos]) || tag[pos] == '/')) pos++;
            var start = pos;
            while (pos < tag.Length && !char.IsWhiteSpace(tag[pos]) && tag[pos] is not '=' and not '/') pos++;
            if (pos == start) { pos++; continue; }
            var key = tag[start..pos];
            while (pos < tag.Length && char.IsWhiteSpace(tag[pos])) pos++;
            var value = "";
            if (pos < tag.Length && tag[pos] == '=')
            {
                pos++;
                while (pos < tag.Length && char.IsWhiteSpace(tag[pos])) pos++;
                if (pos < tag.Length && tag[pos] is '"' or '\'')
                {
                    var quote = tag[pos++];
                    start = pos;
                    while (pos < tag.Length && tag[pos] != quote) pos++;
                    value = tag[start..pos];
                    if (pos < tag.Length) pos++;
                }
                else
                {
                    start = pos;
                    while (pos < tag.Length && !char.IsWhiteSpace(tag[pos])) pos++;
                    value = tag[start..pos];
                }
            }
            attrs.TryAdd(key, WebUtility.HtmlDecode(value));
        }
        return attrs;
    }

    private static bool IsHidden(Dictionary<string, string> attrs)
    {
        if (attrs.ContainsKey("hidden") || string.Equals(attrs.GetValueOrDefault("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            return true;
        var style = (attrs.GetValueOrDefault("style") ?? "").Replace(" ", "").Replace("\t", "").ToLowerInvariant();
        return style.Contains("display:none", StringComparison.Ordinal) || style.Contains("visibility:hidden", StringComparison.Ordinal);
    }

    private static bool Resolve(Uri? basis, string value, out Uri? uri)
    {
        uri = null;
        var input = value.Trim();
        if (input.Length == 0 || input.Length > WebUrlGuard.MaxUrlLength || input.Any(char.IsControl) || input.Contains('\\')) return false;
        if (!(basis is not null ? Uri.TryCreate(basis, input, out uri) : Uri.TryCreate(input, UriKind.Absolute, out uri))) return false;
        return uri is not null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               uri.UserInfo.Length == 0 && uri.AbsoluteUri.Length <= WebUrlGuard.MaxUrlLength;
    }

    private static string Limited(string value) => Cut(value.Trim(), 1024);
    private static string Normalize(string value) => string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string Cut(string value, int length) =>
        value.Length <= length ? value : value[..(length > 0 && char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];

    private sealed class TextBuffer(int limit)
    {
        private readonly StringBuilder _text = new();
        private int _break;
        private bool _space;
        public bool Truncated { get; private set; }
        public void Break(int count) { _break = Math.Max(_break, count); _space = false; }
        public void Add(string value)
        {
            foreach (var c in value)
            {
                if (char.IsWhiteSpace(c)) { _space = true; continue; }
                if (_text.Length > 0)
                {
                    if (_break > 0) { for (var i = 0; i < _break; i++) Append('\n'); }
                    else if (_space) Append(' ');
                }
                _break = 0;
                _space = false;
                Append(c);
            }
        }
        private void Append(char c)
        {
            if (_text.Length < limit) _text.Append(c);
            else Truncated = true;
        }
        public override string ToString()
        {
            if (_text.Length > 0 && char.IsHighSurrogate(_text[^1])) { _text.Length--; Truncated = true; }
            return _text.ToString().TrimEnd();
        }
    }
}
