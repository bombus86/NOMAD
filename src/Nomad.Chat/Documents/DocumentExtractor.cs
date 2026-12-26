using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Nomad.Core.Errors;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Nomad.Chat.Documents;

/// <summary>Помилка вилучення тексту з документа зі стабільним кодом NOMAD.</summary>
public sealed class DocumentExtractionException : Exception
{
    public string Code { get; }

    public DocumentExtractionException(string code, string message) : base(message)
    {
        Code = code;
    }
}

public sealed class ExtractedDocument
{
    public string Format { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Title { get; init; }
    public int Pages { get; init; }
    public List<string> Warnings { get; init; } = new();
    public bool HasMacros { get; init; }
    public bool Truncated { get; init; }
}

public static class DocumentFormats
{
    public const string Txt = "txt";
    public const string Md = "md";
    public const string Pdf = "pdf";
    public const string Docx = "docx";
    public const string Rtf = "rtf";
    public const string Text = "text";
    public const string Builtin = "builtin";

    public static readonly string[] Importable = { Txt, Md, Pdf, Docx, Rtf };
    public static readonly string[] Binary = { Pdf, Docx, Rtf };

    /// <summary>Визначає формат за розширенням імені файлу. Повертає false для непідтримуваних форматів.</summary>
    public static bool TryDetect(string? filename, out string format)
    {
        format = "";
        if (string.IsNullOrWhiteSpace(filename)) return false;
        var ext = Path.GetExtension(filename).ToLowerInvariant();
        format = ext switch
        {
            ".txt" => Txt,
            ".md" or ".markdown" => Md,
            ".pdf" => Pdf,
            ".docx" => Docx,
            ".rtf" => Rtf,
            _ => ""
        };
        return format.Length > 0;
    }

    public static bool IsBinary(string format) => Binary.Contains(format);

    public static bool IsSupportedFormat(string format) =>
        format is Txt or Md or Pdf or Docx or Rtf or Text or Builtin;
}

/// <summary>
/// Безпечне вилучення тексту з документів TXT, MD, PDF, DOCX, RTF.
/// Активний вміст (макроси, скрипти, вбудовані об'єкти) ніколи не виконується:
/// DOCX читається як ZIP + XML (лише word/document.xml), PDF — через PdfPig, RTF — власним парсером.
/// Текст документа завжди є даними, а не інструкціями.
/// </summary>
public static class DocumentExtractor
{
    private const int MaxDocxXmlBytes = 64 * 1024 * 1024;
    private const int MaxPdfPages = 3000;

    static DocumentExtractor()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { /* не критично */ }
    }

    public static ExtractedDocument Extract(string format, byte[] bytes, string? filename, int maxChars)
    {
        if (maxChars < 1000) maxChars = 1000;
        if (bytes.Length == 0)
            throw new DocumentExtractionException(NomadErrorCodes.KbEmptyDocument, "Документ порожній: файл не містить даних.");
        return format switch
        {
            DocumentFormats.Txt or DocumentFormats.Md or DocumentFormats.Text => ExtractPlainText(format, bytes, maxChars),
            DocumentFormats.Pdf => ExtractPdf(bytes, maxChars),
            DocumentFormats.Docx => ExtractDocx(bytes, maxChars),
            DocumentFormats.Rtf => ExtractRtf(bytes, maxChars),
            _ => throw new DocumentExtractionException(NomadErrorCodes.KbUnsupportedFormat,
                $"Формат '{format}' не підтримується. Дозволено: TXT, MD, PDF, DOCX, RTF.")
        };
    }

    // ---------- TXT / MD ----------

    private static ExtractedDocument ExtractPlainText(string format, byte[] bytes, int maxChars)
    {
        string text;
        try
        {
            // Строгий UTF-8: некоректні послідовності відхиляються, а не замінюються символами '?'.
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidEncoding,
                "Файл не є коректним UTF-8. Збережіть документ у кодуванні UTF-8 (.txt або .md).");
        }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        if (text.IndexOf('\0') >= 0)
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidEncoding,
                "Файл містить нульові байти (схоже на бінарний). Очікується текст UTF-8 (.txt або .md).");

        var warnings = new List<string>();
        var truncated = false;
        if (text.Length > maxChars)
        {
            text = text[..maxChars];
            truncated = true;
            warnings.Add($"Текст обрізано до {maxChars} символів (ліміт chat.maxExtractedChars).");
        }
        return new ExtractedDocument { Format = format, Text = text, Warnings = warnings, Truncated = truncated };
    }

    // ---------- PDF ----------

    private static ExtractedDocument ExtractPdf(byte[] bytes, int maxChars)
    {
        // Перевірка сигнатури: PdfPig може терпимо ставитися до сміття, але користувачу потрібна чесна помилка.
        var header = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        if (!header.Contains("%PDF-", StringComparison.Ordinal))
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                "Файл не є коректним PDF (відсутня сигнатура %PDF-).");

        var warnings = new List<string>();
        var sb = new StringBuilder();
        var pages = 0;
        string? title = null;
        try
        {
            using var pdf = PdfDocument.Open(bytes);
            pages = pdf.NumberOfPages;
            try
            {
                var infoTitle = pdf.Information?.Title;
                if (!string.IsNullOrWhiteSpace(infoTitle)) title = infoTitle.Trim();
            }
            catch
            {
                // Метадані PDF необов'язкові.
            }

            var processed = 0;
            for (var number = 1; number <= pages; number++)
            {
                if (sb.Length >= maxChars) break;
                var page = pdf.GetPage(number);
                processed = number;
                var words = page.GetWords().ToList();
                if (words.Count > 0)
                {
                    // Групуємо слова у рядки за вертикальною координатою (знизу вгору), у рядку — зліва направо.
                    var ordered = words.OrderByDescending(w => Math.Round(w.BoundingBox.Bottom, 1))
                        .ThenBy(w => w.BoundingBox.Left).ToList();
                    var line = new List<string>();
                    var lastY = double.NaN;
                    foreach (var word in ordered)
                    {
                        var y = word.BoundingBox.Bottom;
                        if (!double.IsNaN(lastY) && Math.Abs(y - lastY) > 3)
                        {
                            if (line.Count > 0) sb.AppendLine(string.Join(" ", line));
                            line.Clear();
                        }
                        line.Add(word.Text);
                        lastY = y;
                    }
                    if (line.Count > 0) sb.AppendLine(string.Join(" ", line));
                    sb.AppendLine();
                }
                else
                {
                    var pageText = page.Text;
                    if (!string.IsNullOrWhiteSpace(pageText)) sb.AppendLine(pageText.Trim());
                }
            }

            if (pages > MaxPdfPages)
                warnings.Add($"PDF містить {pages} сторінок; оброблено перші {Math.Min(pages, MaxPdfPages)}.");

            var extracted = sb.ToString().Trim();
            if (extracted.Length == 0)
            {
                throw new DocumentExtractionException(NomadErrorCodes.KbScannedPdf,
                    "PDF не містить текстового шару (схоже, це скановані зображення). OCR не виконується, тому документ не додано.");
            }

            var truncated = false;
            if (extracted.Length > maxChars)
            {
                extracted = extracted[..maxChars];
                truncated = true;
                warnings.Add($"Текст обрізано до {maxChars} символів (ліміт chat.maxExtractedChars).");
            }
            return new ExtractedDocument
            {
                Format = DocumentFormats.Pdf, Text = extracted, Title = title, Pages = pages,
                Warnings = warnings, Truncated = truncated
            };
        }
        catch (DocumentExtractionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                $"PDF пошкоджено або не вдалося прочитати: {ex.Message}");
        }
    }

    // ---------- DOCX (ZIP + XML, без виконання макросів) ----------

    private static ExtractedDocument ExtractDocx(byte[] bytes, int maxChars)
    {
        var warnings = new List<string>();
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read, leaveOpen: false);
            var documentEntry = zip.GetEntry("word/document.xml")
                                ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase));
            if (documentEntry is null)
                throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                    "DOCX пошкоджено: не знайдено word/document.xml.");

            var hasMacros = zip.Entries.Any(e =>
                e.FullName.Contains("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Contains("vbaData.xml", StringComparison.OrdinalIgnoreCase));
            if (hasMacros)
                warnings.Add("Документ містить макрос. Макрос не виконується; вилучено лише текст.");

            string? title = null;
            var core = zip.GetEntry("docProps/core.xml");
            if (core is not null)
            {
                try
                {
                    using var coreStream = core.Open();
                    var coreDoc = LoadXmlSafe(coreStream, 1024 * 1024);
                    title = coreDoc?.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim();
                }
                catch
                {
                    // Метадані необов'язкові.
                }
            }

            XDocument doc;
            using (var stream = documentEntry.Open())
                doc = LoadXmlSafe(stream, MaxDocxXmlBytes)
                      ?? throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument, "DOCX пошкоджено: не вдалося прочитати XML.");

            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var body = doc.Root?.Element(w + "body");
            if (body is null)
                throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument, "DOCX пошкоджено: відсутній body документа.");

            var sb = new StringBuilder();
            var seenTitle = false;
            WalkDocxBlocks(body, w, sb, ref title, ref seenTitle);

            var text = NormalizeLines(sb.ToString());
            if (text.Length == 0)
                throw new DocumentExtractionException(NomadErrorCodes.KbEmptyDocument, "Документ DOCX не містить тексту.");

            var truncated = false;
            if (text.Length > maxChars)
            {
                text = text[..maxChars];
                truncated = true;
                warnings.Add($"Текст обрізано до {maxChars} символів (ліміт chat.maxExtractedChars).");
            }
            return new ExtractedDocument
            {
                Format = DocumentFormats.Docx, Text = text, Title = string.IsNullOrWhiteSpace(title) ? null : title,
                Warnings = warnings, HasMacros = hasMacros, Truncated = truncated
            };
        }
        catch (DocumentExtractionException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                "DOCX пошкоджено або не є коректним ZIP-документом.");
        }
        catch (Exception ex)
        {
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                $"DOCX пошкоджено або не вдалося прочитати: {ex.Message}");
        }
    }

    private static XDocument? LoadXmlSafe(Stream stream, int maxBytes)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
            MaxCharactersInDocument = maxBytes
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static void WalkDocxBlocks(XElement container, XNamespace w, StringBuilder sb, ref string? title, ref bool seenTitle)
    {
        foreach (var element in container.Elements())
        {
            if (element.Name == w + "p")
            {
                var (text, style) = ReadDocxParagraph(element, w);
                if (text.Length == 0) continue;
                if (!seenTitle && style.Contains("Title", StringComparison.OrdinalIgnoreCase))
                {
                    title = text;
                    seenTitle = true;
                }
                if (style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                    style.Contains("Заголов", StringComparison.OrdinalIgnoreCase))
                    sb.Append("## ").AppendLine(text);
                else
                    sb.AppendLine(text);
            }
            else if (element.Name == w + "tbl")
            {
                foreach (var row in element.Elements(w + "tr"))
                {
                    var cells = new List<string>();
                    foreach (var cell in row.Elements(w + "tc"))
                    {
                        var cellText = new StringBuilder();
                        foreach (var p in cell.Descendants(w + "p"))
                        {
                            var (t, _) = ReadDocxParagraph(p, w);
                            if (t.Length == 0) continue;
                            if (cellText.Length > 0) cellText.Append(' ');
                            cellText.Append(t);
                        }
                        cells.Add(cellText.ToString().Trim());
                    }
                    if (cells.Any(c => c.Length > 0))
                        sb.AppendLine(string.Join(" | ", cells));
                }
                sb.AppendLine();
            }
            else if (element.Name == w + "sdt")
            {
                var content = element.Element(w + "sdtContent");
                if (content is not null) WalkDocxBlocks(content, w, sb, ref title, ref seenTitle);
            }
        }
    }

    private static (string Text, string Style) ReadDocxParagraph(XElement paragraph, XNamespace w)
    {
        var style = paragraph.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
        var sb = new StringBuilder();
        foreach (var node in paragraph.Descendants())
        {
            if (node.Name == w + "t")
            {
                sb.Append(node.Value);
            }
            else if (node.Name == w + "tab")
            {
                sb.Append('\t');
            }
            else if (node.Name == w + "br" || node.Name == w + "cr")
            {
                sb.Append('\n');
            }
            else if (node.Name == w + "noBreakHyphen")
            {
                sb.Append('-');
            }
        }
        var text = sb.ToString().Trim();
        return (text, style);
    }

    // ---------- RTF (власний безпечний парсер) ----------

    private static ExtractedDocument ExtractRtf(byte[] bytes, int maxChars)
    {
        var raw = Encoding.Latin1.GetString(bytes);
        var start = raw.IndexOf("{\\rtf", StringComparison.Ordinal);
        if (start < 0)
            throw new DocumentExtractionException(NomadErrorCodes.KbInvalidDocument,
                "Файл не є коректним RTF (відсутній заголовок {\\rtf).");

        var warnings = new List<string>();
        var parser = new RtfParser(raw[start..]);
        var text = parser.Parse();
        if (parser.Truncated)
            warnings.Add("RTF обрізано: перевищено ліміт обсягу тексту.");
        text = NormalizeLines(text);
        if (text.Length == 0)
            throw new DocumentExtractionException(NomadErrorCodes.KbEmptyDocument, "Документ RTF не містить тексту.");

        var truncated = false;
        if (text.Length > maxChars)
        {
            text = text[..maxChars];
            truncated = true;
            warnings.Add($"Текст обрізано до {maxChars} символів (ліміт chat.maxExtractedChars).");
        }
        return new ExtractedDocument
        {
            Format = DocumentFormats.Rtf, Text = text, Warnings = warnings, Truncated = truncated
        };
    }

    /// <summary>Нормалізація рядків: прибирає зайві пробіли, порожні рядки та пробіли на краях.</summary>
    private static string NormalizeLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        var blank = 0;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Replace('\u00A0', ' ').Trim();
            if (line.Length == 0)
            {
                blank++;
                continue;
            }
            if (sb.Length > 0 && blank > 0) sb.Append('\n');
            sb.AppendLine(line);
            blank = 0;
        }
        return sb.ToString().Trim();
    }

    /// <summary>Мінімальний потоковий парсер RTF: групи, керуючі слова, \'hh, \uN, пропуск таблиць і зображень.</summary>
    private sealed class RtfParser
    {
        private static readonly HashSet<string> SkipDestinations = new(StringComparer.Ordinal)
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "objdata", "header", "footer",
            "headerl", "headerr", "headerf", "footerl", "footerr", "footerf", "footnote", "annotation",
            "listtable", "listoverridetable", "revtbl", "rsidtbl", "generator", "xmlnstbl", "themedata",
            "colorschememapping", "latentstyles", "datastore", "panose", "bkmkstart", "bkmkend",
            "nonshppict", "shppict", "sp", "sv", "fldinst", "filetbl", "pgdsctbl", "wgrffmtfilter",
            "mmathPr", "blipuid", "fchars", "lchars", "template", "private", "xe", "tc", "txe", "rxe"
        };

        private readonly string _s;
        private readonly StringBuilder _sb = new();
        private readonly Stack<(bool Skip, int UcSkip)> _stack = new();
        private bool _skip;
        private int _ucSkip = 1;
        private int _pendingSkip;
        private Encoding _encoding = Encoding.GetEncoding(1252);
        private int _index;

        public bool Truncated { get; private set; }
        private const int HardCharLimit = 4_000_000;

        public RtfParser(string source) => _s = source;

        public string Parse()
        {
            while (_index < _s.Length && _sb.Length < HardCharLimit)
            {
                var c = _s[_index++];
                switch (c)
                {
                    case '{':
                        // Вкладені групи всередині пропущеної групи (fonttbl, pict тощо) теж пропускаються.
                        _stack.Push((_skip, _ucSkip));
                        break;
                    case '}':
                        if (_stack.Count > 0)
                        {
                            var (skip, uc) = _stack.Pop();
                            _skip = skip;
                            _ucSkip = uc;
                        }
                        break;
                    case '\\':
                        HandleControl();
                        break;
                    case '\r':
                    case '\n':
                        break;
                    default:
                        if (_pendingSkip > 0)
                        {
                            _pendingSkip--;
                            break;
                        }
                        if (!_skip) _sb.Append(c);
                        break;
                }
            }
            if (_sb.Length >= HardCharLimit) Truncated = true;
            return _sb.ToString();
        }

        private void HandleControl()
        {
            if (_index >= _s.Length) return;
            var c = _s[_index++];

            if (c == '\'')
            {
                if (_index + 2 <= _s.Length && TryHex(_s[_index], out var hi) && TryHex(_s[_index + 1], out var lo))
                {
                    _index += 2;
                    var b = (byte)((hi << 4) | lo);
                    if (_pendingSkip > 0) { _pendingSkip--; return; }
                    if (_skip) return;
                    try { _sb.Append(_encoding.GetString(new[] { b })); }
                    catch { _sb.Append((char)b); }
                }
                return;
            }

            if (!char.IsLetter(c))
            {
                switch (c)
                {
                    case '\\': case '{': case '}':
                        if (_pendingSkip > 0) { _pendingSkip--; return; }
                        if (!_skip) _sb.Append(c);
                        break;
                    case '~': if (!_skip) _sb.Append('\u00A0'); break;
                    case '-': if (!_skip) _sb.Append('\u00AD'); break;
                    case '_': if (!_skip) _sb.Append('\u2011'); break;
                    case '*':
                        // Ігнорована група {\*\...}: пропускаємо до кінця групи.
                        _skip = true;
                        break;
                    case '\r': case '\n': break;
                }
                return;
            }

            var start = _index - 1;
            while (_index < _s.Length && char.IsLetter(_s[_index])) _index++;
            var word = _s[start.._index];

            var negative = false;
            var numStart = _index;
            if (_index < _s.Length && _s[_index] == '-') { negative = true; _index++; }
            var digitsStart = _index;
            while (_index < _s.Length && char.IsDigit(_s[_index])) _index++;
            int param = 0;
            if (_index > digitsStart)
            {
                _ = int.TryParse(_s[digitsStart.._index], out param);
                if (negative) param = -param;
            }
            else
            {
                negative = false;
            }

            // Пробіл-роздільник після керуючого слова поглинається.
            if (_index < _s.Length && _s[_index] == ' ') _index++;

            if (word == "uc")
            {
                _ucSkip = Math.Clamp(param, 0, 10);
                return;
            }
            if (word == "u")
            {
                if (_pendingSkip > 0) { _pendingSkip--; return; }
                if (!_skip)
                {
                    var code = param < 0 ? param + 65536 : param;
                    if (code > 0 && code <= 0xFFFF) _sb.Append((char)code);
                }
                _pendingSkip = _ucSkip;
                return;
            }
            if (word == "bin")
            {
                _index = Math.Min(_s.Length, _index + Math.Max(0, param));
                return;
            }
            if (word == "ansicpg")
            {
                try
                {
                    var enc = Encoding.GetEncoding(param);
                    if (enc is not null) _encoding = enc;
                }
                catch
                {
                    // Невідома кодова сторінка — залишаємо поточну.
                }
                return;
            }
            if (SkipDestinations.Contains(word))
            {
                _skip = true;
                return;
            }
            if (_pendingSkip > 0) { _pendingSkip--; return; }
            if (_skip) return;

            switch (word)
            {
                case "par":
                case "line":
                    _sb.Append('\n');
                    break;
                case "page":
                    _sb.Append("\n\n");
                    break;
                case "tab":
                    _sb.Append('\t');
                    break;
                case "cell":
                    _sb.Append('\t');
                    break;
                case "row":
                    _sb.Append('\n');
                    break;
                case "emdash": _sb.Append('\u2014'); break;
                case "endash": _sb.Append('\u2013'); break;
                case "lquote": _sb.Append('\u2018'); break;
                case "rquote": _sb.Append('\u2019'); break;
                case "ldblquote": _sb.Append('\u201C'); break;
                case "rdblquote": _sb.Append('\u201D'); break;
                case "bullet": _sb.Append('\u2022'); break;
            }
        }

        private static bool TryHex(char c, out int value)
        {
            if (c is >= '0' and <= '9') { value = c - '0'; return true; }
            if (c is >= 'a' and <= 'f') { value = c - 'a' + 10; return true; }
            if (c is >= 'A' and <= 'F') { value = c - 'A' + 10; return true; }
            value = 0;
            return false;
        }
    }
}
