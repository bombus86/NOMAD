using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Api;
using Nomad.Core.Errors;

namespace Nomad.Tests;

/// <summary>STANDARD-01: документи (TXT/MD/PDF/DOCX/RTF), база знань, фільтри, пакетний імпорт, пам'ять, стани LLM.</summary>
public sealed class Standard01Tests
{
    private sealed class Host : IAsyncDisposable
    {
        public NomadApplication App { get; }
        public NomadApiHost Api { get; }
        public HttpClient Http { get; }

        private Host(NomadApplication app, NomadApiHost api)
        {
            App = app;
            Api = api;
            Http = new HttpClient { BaseAddress = new Uri(api.Runtime.BaseUrl), Timeout = TimeSpan.FromSeconds(20) };
            Http.DefaultRequestHeaders.Add("X-Nomad-Token", app.Config.Api.AuthToken);
        }

        public static async Task<Host> StartAsync(string label)
        {
            var ws = new TestWorkspace(label);
            ws.WriteBaseConfig(port: TestWorkspace.FreePort());
            var app = NomadApplication.Create(ws.Root, applyCpuLimit: false);
            var api = await NomadApiHost.StartAsync(app);
            return new Host(app, api);
        }

        public async Task<JsonDocument> GetOkAsync(string path)
        {
            var response = await Http.GetAsync(path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"GET {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async Task<JsonDocument> PostOkAsync(string path, object body)
        {
            var response = await Http.PostAsync(path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"POST {path} -> {(int)response.StatusCode}: {text}");
            return JsonDocument.Parse(text);
        }

        public async Task<(HttpStatusCode Status, string Body)> UploadAsync(string filename, byte[] bytes, string origin = "USER", string? language = "uk")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/upload");
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
            request.Headers.TryAddWithoutValidation("X-Filename", Uri.EscapeDataString(filename));
            request.Headers.TryAddWithoutValidation("X-Origin", origin);
            if (language is not null) request.Headers.TryAddWithoutValidation("X-Language", language);
            var response = await Http.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await Api.DisposeAsync();
            App.Dispose();
        }
    }

    private static string ErrorCode(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private static string Esc(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static void WriteZipEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static byte[] BuildDocx(string coreTitle, string heading, string paragraph, string? tableCell = null, bool withMacros = false)
    {
        var table = tableCell is null
            ? ""
            : $"<w:tbl><w:tr><w:tc><w:p><w:r><w:t>{Esc(tableCell)}</w:t></w:r></w:p></w:tc>" +
              "<w:tc><w:p><w:r><w:t>Друга комірка</w:t></w:r></w:p></w:tc></w:tr></w:tbl>";
        var document =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
            $"<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>{Esc(heading)}</w:t></w:r></w:p>" +
            $"<w:p><w:r><w:t>{Esc(paragraph)}</w:t></w:r></w:p>" +
            table +
            "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/></w:sectPr></w:body></w:document>";
        var core =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" " +
            "xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
            $"<dc:title>{Esc(coreTitle)}</dc:title></cp:coreProperties>";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(zip, "[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            WriteZipEntry(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            WriteZipEntry(zip, "word/document.xml", document);
            WriteZipEntry(zip, "docProps/core.xml", core);
            if (withMacros) WriteZipEntry(zip, "word/vbaProject.bin", "fake macro payload that must never be executed");
        }
        return ms.ToArray();
    }

    private static byte[] BuildRtf(string asciiPrefix, string cyrillic)
    {
        var unicode = string.Concat(cyrillic.Select(ch => $"\\u{(int)ch}?"));
        var rtf = $@"{{\rtf1\ansi\ansicpg1252\deff0{{\fonttbl{{\f0 Arial;}}}}{{\colortbl;\red0\green0\blue0;}}{{\info{{\title HiddenTitle}}}}{{\*\generator FakeGen;}}\f0\fs24 {asciiPrefix}\par {unicode}\par}}";
        return Encoding.ASCII.GetBytes(rtf);
    }

    /// <summary>Мінімальний PDF: із текстовим шаром (Type1 Helvetica) або без нього (імітація сканованого).</summary>
    private static byte[] BuildPdf(string? text)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"
        };
        if (text is null)
        {
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        }
        else
        {
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>");
            objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            var escaped = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            var stream = $"BT /F1 24 Tf 72 700 Td ({escaped}) Tj ET";
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream");
        }

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var off in offsets) sb.Append(off.ToString("0000000000")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n")
          .Append(xrefPos).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Fact]
    public async Task Documents_Import_Formats_Search_Filters_Update_AndCommands()
    {
        await using var h = await Host.StartAsync("std01docs");

        // ---------- DOCX (USER): заголовок із docProps/core.xml, заголовок-стиль, таблиця ----------
        string docxId;
        var docxBytes = BuildDocx("Дослідження бурштину", "Розділ перший", "Унікальний термін DOCX: зоряний бурштин.", "Комірка таблиці");
        var docxUpload = await h.UploadAsync("Звіт.docx", docxBytes);
        Assert.True(docxUpload.Status == HttpStatusCode.OK, docxUpload.Body);
        using (var doc = JsonDocument.Parse(docxUpload.Body))
        {
            var d = doc.RootElement.GetProperty("document");
            docxId = d.GetProperty("id").GetString()!;
            Assert.Equal("docx", d.GetProperty("sourceType").GetString());
            Assert.Equal("USER", d.GetProperty("origin").GetString());
            Assert.Equal("Дослідження бурштину", d.GetProperty("title").GetString());
            Assert.Equal("Звіт.docx", d.GetProperty("sourceName").GetString());
            Assert.Equal(docxBytes.Length, d.GetProperty("originalSizeBytes").GetInt64());
            Assert.True(d.GetProperty("chunkCount").GetInt32() >= 1);
        }
        using (var full = await h.GetOkAsync("/api/knowledge/documents/" + docxId))
        {
            var content = full.RootElement.GetProperty("content").GetString()!;
            Assert.Contains("зоряний бурштин", content);
            Assert.Contains("Комірка таблиці", content);
            Assert.Contains("## Розділ перший", content);
        }

        // Пошук за змістом повертає джерело: sourceName, sourceType, origin, documentId
        using (var search = await h.PostOkAsync("/api/knowledge/search", new { query = "зоряний бурштин", language = "uk" }))
        {
            var root = search.RootElement;
            Assert.True(root.GetProperty("count").GetInt32() >= 1);
            var hit = root.GetProperty("results").EnumerateArray().First(r => r.GetProperty("documentId").GetString() == docxId);
            Assert.Equal("docx", hit.GetProperty("sourceType").GetString());
            Assert.Equal("USER", hit.GetProperty("origin").GetString());
            Assert.Equal("Звіт.docx", hit.GetProperty("sourceName").GetString());
            Assert.Contains("бурштин", hit.GetProperty("snippet").GetString());
        }

        // Повторний імпорт того самого вмісту — дублікат не створюється
        var dup = await h.UploadAsync("Звіт копія.docx", docxBytes);
        Assert.Equal(HttpStatusCode.OK, dup.Status);
        using (var dupDoc = JsonDocument.Parse(dup.Body))
        {
            Assert.True(dupDoc.RootElement.GetProperty("duplicate").GetBoolean());
            Assert.Equal(docxId, dupDoc.RootElement.GetProperty("document").GetProperty("id").GetString());
            Assert.Contains("уже є", dupDoc.RootElement.GetProperty("message").GetString());
        }

        // ---------- DOCX із макросом: текст вилучено, макрос не виконується, є попередження ----------
        string macroId;
        var macroUpload = await h.UploadAsync("Макро.docx", BuildDocx("Макродокумент", "Макро", "Термін макродокумента: мідний пелікан."));
        // (без макросу — контроль)
        Assert.Equal(HttpStatusCode.OK, macroUpload.Status);
        using (var macroDoc = JsonDocument.Parse(macroUpload.Body))
            macroId = macroDoc.RootElement.GetProperty("document").GetProperty("id").GetString()!;
        Assert.False(string.IsNullOrEmpty(macroId));

        string macroId2;
        var realMacro = await h.UploadAsync("Справжній макрос.docx",
            BuildDocx("Справжній макрос", "Макро", "Термін із макросом: вольфрамовий кит.", withMacros: true));
        Assert.Equal(HttpStatusCode.OK, realMacro.Status);
        using (var m = JsonDocument.Parse(realMacro.Body))
        {
            macroId2 = m.RootElement.GetProperty("document").GetProperty("id").GetString()!;
            var warnings = m.RootElement.GetProperty("warnings").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Contains(warnings, w => w.Contains("макрос", StringComparison.OrdinalIgnoreCase));
        }
        using (var search = await h.PostOkAsync("/api/knowledge/search", new { query = "вольфрамовий кит", language = "uk" }))
            Assert.Contains(search.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == macroId2);

        // ---------- RTF: таблиці шрифтів/інформації пропускаються, кирилиця через \uN ----------
        string rtfId;
        var rtfUpload = await h.UploadAsync("Нотатка.rtf", BuildRtf("RTF sample text", "срібний дельфін"));
        Assert.True(rtfUpload.Status == HttpStatusCode.OK, rtfUpload.Body);
        using (var rtf = JsonDocument.Parse(rtfUpload.Body))
        {
            var d = rtf.RootElement.GetProperty("document");
            rtfId = d.GetProperty("id").GetString()!;
            Assert.Equal("rtf", d.GetProperty("sourceType").GetString());
            Assert.Equal("Нотатка.rtf", d.GetProperty("sourceName").GetString());
        }
        using (var full = await h.GetOkAsync("/api/knowledge/documents/" + rtfId))
        {
            var content = full.RootElement.GetProperty("content").GetString()!;
            Assert.Contains("срібний дельфін", content);
            Assert.DoesNotContain("HiddenTitle", content);
            Assert.DoesNotContain("Arial", content);
            Assert.DoesNotContain("FakeGen", content);
        }
        using (var search = await h.PostOkAsync("/api/knowledge/search", new { query = "срібний дельфін", language = "uk" }))
            Assert.Contains(search.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == rtfId && r.GetProperty("sourceType").GetString() == "rtf");

        // ---------- PDF: текстовий шар вилучається ----------
        string pdfId;
        var pdfUpload = await h.UploadAsync("Sample.pdf", BuildPdf("Hello NOMAD PDF quantum"));
        Assert.True(pdfUpload.Status == HttpStatusCode.OK, pdfUpload.Body);
        using (var pdf = JsonDocument.Parse(pdfUpload.Body))
        {
            var d = pdf.RootElement.GetProperty("document");
            pdfId = d.GetProperty("id").GetString()!;
            Assert.Equal("pdf", d.GetProperty("sourceType").GetString());
            Assert.Equal(1, d.GetProperty("pageCount").GetInt32());
        }
        using (var search = await h.PostOkAsync("/api/knowledge/search", new { query = "quantum", language = "uk" }))
            Assert.Contains(search.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == pdfId && r.GetProperty("sourceType").GetString() == "pdf");

        // ---------- PDF без текстового шару (сканований): чесне повідомлення, OCR не виконується ----------
        var scanned = await h.UploadAsync("Scan.pdf", BuildPdf(null));
        Assert.Equal(HttpStatusCode.BadRequest, scanned.Status);
        Assert.Equal(NomadErrorCodes.KbScannedPdf, ErrorCode(scanned.Body));
        Assert.Contains("OCR", scanned.Body);

        // ---------- Некоректний RTF / EPUB / підроблений DOCX: помилка без падіння NOMAD ----------
        var badRtf = await h.UploadAsync("broken.rtf", Encoding.ASCII.GetBytes("not an rtf file"));
        Assert.Equal(HttpStatusCode.BadRequest, badRtf.Status);
        Assert.Equal(NomadErrorCodes.KbInvalidDocument, ErrorCode(badRtf.Body));

        var badDocx = await h.UploadAsync("broken.docx", Encoding.UTF8.GetBytes("not a zip archive"));
        Assert.Equal(HttpStatusCode.BadRequest, badDocx.Status);
        Assert.Equal(NomadErrorCodes.KbInvalidDocument, ErrorCode(badDocx.Body));

        var epub = await h.UploadAsync("book.epub", Encoding.UTF8.GetBytes("epub not supported"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, epub.Status);
        Assert.Equal(NomadErrorCodes.KbUnsupportedFormat, ErrorCode(epub.Body));

        // Чат і пошук працюють після помилкових імпортів
        using (var still = await h.PostOkAsync("/api/knowledge/search", new { query = "срібний дельфін", language = "uk" }))
            Assert.True(still.RootElement.GetProperty("count").GetInt32() >= 1);

        // ---------- Фільтри пошуку: походження, тип, лише назва ----------
        using (var none = await h.PostOkAsync("/api/knowledge/search", new { query = "зоряний бурштин", origin = "UNVERIFIED", language = "uk" }))
        {
            Assert.Equal(0, none.RootElement.GetProperty("count").GetInt32());
            Assert.Equal("UNVERIFIED", none.RootElement.GetProperty("originFilter").GetString());
        }
        using (var userOnly = await h.PostOkAsync("/api/knowledge/search", new { query = "зоряний бурштин", origin = "USER", type = "docx", language = "uk" }))
        {
            Assert.True(userOnly.RootElement.GetProperty("count").GetInt32() >= 1);
            Assert.All(userOnly.RootElement.GetProperty("results").EnumerateArray(), r =>
            {
                Assert.Equal("USER", r.GetProperty("origin").GetString());
                Assert.Equal("docx", r.GetProperty("sourceType").GetString());
            });
        }
        using (var pdfOnly = await h.PostOkAsync("/api/knowledge/search", new { query = "quantum", type = "pdf", language = "uk" }))
        {
            Assert.True(pdfOnly.RootElement.GetProperty("count").GetInt32() >= 1);
            Assert.All(pdfOnly.RootElement.GetProperty("results").EnumerateArray(),
                r => Assert.Equal("pdf", r.GetProperty("sourceType").GetString()));
        }
        using (var titleHit = await h.PostOkAsync("/api/knowledge/search", new { query = "бурштину", titleOnly = true, language = "uk" }))
        {
            Assert.True(titleHit.RootElement.GetProperty("titleOnly").GetBoolean());
            Assert.Contains(titleHit.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == docxId);
        }
        using (var titleMiss = await h.PostOkAsync("/api/knowledge/search", new { query = "зоряний", titleOnly = true, language = "uk" }))
            Assert.Equal(0, titleMiss.RootElement.GetProperty("count").GetInt32());

        var badFilter = await h.Http.PostAsync("/api/knowledge/search",
            new StringContent(JsonSerializer.Serialize(new { query = "тест", origin = "BAD" }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badFilter.StatusCode);
        Assert.Equal(NomadErrorCodes.ValidationFailed, ErrorCode(await badFilter.Content.ReadAsStringAsync()));

        // ---------- Список документів із фільтрами ----------
        using (var docs = await h.GetOkAsync("/api/knowledge/documents?type=docx&origin=USER"))
        {
            var arr = docs.RootElement.GetProperty("documents").EnumerateArray().ToList();
            Assert.NotEmpty(arr);
            Assert.All(arr, d =>
            {
                Assert.Equal("docx", d.GetProperty("sourceType").GetString());
                Assert.Equal("USER", d.GetProperty("origin").GetString());
            });
            Assert.Contains(arr, d => d.GetProperty("id").GetString() == docxId);
        }
        using (var docs = await h.GetOkAsync("/api/knowledge/documents?origin=SYSTEM&type=builtin"))
        {
            var arr = docs.RootElement.GetProperty("documents").EnumerateArray().ToList();
            Assert.True(arr.Count >= 21);
            Assert.All(arr, d => Assert.Equal("SYSTEM", d.GetProperty("origin").GetString()));
        }

        // ---------- Оновлення назви й тексту: переіндексація, старі фрагменти зникають ----------
        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/knowledge/documents/" + docxId))
        {
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                title = "Оновлений звіт",
                content = "Оновлений вміст: кварцовий метелик танцює над озером."
            }), Encoding.UTF8, "application/json");
            var response = await h.Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            using var updated = JsonDocument.Parse(body);
            Assert.Equal("Оновлений звіт", updated.RootElement.GetProperty("document").GetProperty("title").GetString());
        }
        using (var old = await h.PostOkAsync("/api/knowledge/search", new { query = "зоряний бурштин", language = "uk" }))
            Assert.DoesNotContain(old.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == docxId);
        using (var fresh = await h.PostOkAsync("/api/knowledge/search", new { query = "кварцовий метелик", language = "uk" }))
            Assert.Contains(fresh.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == docxId);
        using (var byTitle = await h.PostOkAsync("/api/knowledge/search", new { query = "Оновлений звіт", titleOnly = true, language = "uk" }))
            Assert.Contains(byTitle.RootElement.GetProperty("results").EnumerateArray(),
                r => r.GetProperty("documentId").GetString() == docxId);

        // Системний (вбудований) документ редагувати не можна
        string systemDocId;
        using (var sys = await h.GetOkAsync("/api/knowledge/documents?origin=SYSTEM&type=builtin"))
            systemDocId = sys.RootElement.GetProperty("documents")[0].GetProperty("id").GetString()!;
        using (var request = new HttpRequestMessage(HttpMethod.Put, "/api/knowledge/documents/" + systemDocId))
        {
            request.Content = new StringContent(JsonSerializer.Serialize(new { title = "Спроба змінити SYSTEM" }), Encoding.UTF8, "application/json");
            var response = await h.Http.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(NomadErrorCodes.ValidationFailed, ErrorCode(await response.Content.ReadAsStringAsync()));
        }

        // ---------- Команди чату /docs list|show|delete ----------
        using (var list = await h.PostOkAsync("/api/messages", new { text = "/docs list docx" }))
        {
            var cmd = list.RootElement.GetProperty("command");
            Assert.Equal("docs", cmd.GetProperty("action").GetString());
            Assert.All(cmd.GetProperty("documents").EnumerateArray(),
                d => Assert.Equal("docx", d.GetProperty("sourceType").GetString()));
        }
        using (var show = await h.PostOkAsync("/api/messages", new { text = "/docs show " + docxId }))
        {
            var cmd = show.RootElement.GetProperty("command");
            Assert.Equal("docs_show", cmd.GetProperty("action").GetString());
            Assert.Equal(docxId, cmd.GetProperty("document").GetProperty("id").GetString());
            Assert.Contains("кварцовий метелик", cmd.GetProperty("text").GetString());
        }
        using (var del = await h.PostOkAsync("/api/messages", new { text = "/docs delete " + docxId }))
        {
            var cmd = del.RootElement.GetProperty("command");
            Assert.Equal("docs_delete", cmd.GetProperty("action").GetString());
        }
        var gone = await h.Http.GetAsync("/api/knowledge/documents/" + docxId);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        // Видалення прибирає з індексу
        using (var afterDelete = await h.PostOkAsync("/api/knowledge/search", new { query = "кварцовий метелик", language = "uk" }))
            Assert.Equal(0, afterDelete.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task BatchUpload_ReportsPerFileStatus_AndDoesNotAbortOnErrors()
    {
        await using var h = await Host.StartAsync("std01batch");

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(BuildDocx("Пакетний документ", "Пакет", "Пакетний термін: бронзовий восьминіг.")), "files", "batch1.docx");
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("%PDF-1.4 broken")), "files", "broken.pdf");
        form.Add(new ByteArrayContent(BuildRtf("Batch RTF", "пурпурова чайка")), "files", "batch2.rtf");
        form.Add(new StringContent("USER"), "origin");
        form.Add(new StringContent("uk"), "language");

        var response = await h.Http.PostAsync("/api/knowledge/upload-batch", form);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using (var result = JsonDocument.Parse(body))
        {
            var root = result.RootElement;
            Assert.Equal(3, root.GetProperty("total").GetInt32());
            Assert.Equal(2, root.GetProperty("imported").GetInt32());
            Assert.Equal(0, root.GetProperty("duplicates").GetInt32());
            Assert.Equal(1, root.GetProperty("failed").GetInt32());
            var items = root.GetProperty("results").EnumerateArray().ToList();
            Assert.True(items[0].GetProperty("success").GetBoolean());
            Assert.Equal("docx", items[0].GetProperty("format").GetString());
            Assert.False(items[1].GetProperty("success").GetBoolean());
            Assert.Equal(NomadErrorCodes.KbInvalidDocument, items[1].GetProperty("errorCode").GetString());
            Assert.True(items[2].GetProperty("success").GetBoolean());
            Assert.Equal("rtf", items[2].GetProperty("format").GetString());
        }

        // Повторний імпорт того самого пакета: обидва успішні стають дублікатами
        using var form2 = new MultipartFormDataContent();
        form2.Add(new ByteArrayContent(BuildDocx("Пакетний документ", "Пакет", "Пакетний термін: бронзовий восьминіг.")), "files", "batch1-again.docx");
        form2.Add(new ByteArrayContent(BuildRtf("Batch RTF", "пурпурова чайка")), "files", "batch2-again.rtf");
        form2.Add(new StringContent("USER"), "origin");
        var response2 = await h.Http.PostAsync("/api/knowledge/upload-batch", form2);
        using (var result2 = JsonDocument.Parse(await response2.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2, result2.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(0, result2.RootElement.GetProperty("imported").GetInt32());
            Assert.Equal(2, result2.RootElement.GetProperty("duplicates").GetInt32());
            Assert.Equal(0, result2.RootElement.GetProperty("failed").GetInt32());
            Assert.All(result2.RootElement.GetProperty("results").EnumerateArray(),
                i => Assert.True(i.GetProperty("duplicate").GetBoolean()));
        }

        // Пакет із непідтримуваним форматом не валить решту файлів
        using var form3 = new MultipartFormDataContent();
        form3.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("epub")), "files", "book.epub");
        form3.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("Текст для перевірки пакетного імпорту: смарагдова саламандра.")), "files", "plain.txt");
        form3.Add(new StringContent("USER"), "origin");
        var response3 = await h.Http.PostAsync("/api/knowledge/upload-batch", form3);
        using (var result3 = JsonDocument.Parse(await response3.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2, result3.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(1, result3.RootElement.GetProperty("imported").GetInt32());
            Assert.Equal(1, result3.RootElement.GetProperty("failed").GetInt32());
            var items = result3.RootElement.GetProperty("results").EnumerateArray().ToList();
            Assert.Equal(NomadErrorCodes.KbUnsupportedFormat, items[0].GetProperty("errorCode").GetString());
            Assert.True(items[1].GetProperty("success").GetBoolean());
        }
        using (var search = await h.PostOkAsync("/api/knowledge/search", new { query = "смарагдова саламандра", language = "uk" }))
            Assert.True(search.RootElement.GetProperty("count").GetInt32() >= 1);
    }

    [Fact]
    public async Task MemoryContextEndpoint_UsesOnlyApprovedRecords_AndLlmStateConstantsAreDefined()
    {
        await using var h = await Host.StartAsync("std01mem");

        // Чернетка не потрапляє в контекст пам'яті
        string draftId;
        using (var created = await h.PostOkAsync("/api/memory", new { category = "PREFERENCE", title = "Напій", content = "Користувач любить обліпиховий чай", source = "web" }))
            draftId = created.RootElement.GetProperty("id").GetString()!;
        using (var ctx = await h.GetOkAsync("/api/memory/context?q=" + Uri.EscapeDataString("обліпиховий чай")))
        {
            Assert.Equal(0, ctx.RootElement.GetProperty("items").GetArrayLength());
            Assert.True(ctx.RootElement.TryGetProperty("maxTokens", out _));
            Assert.False(string.IsNullOrWhiteSpace(ctx.RootElement.GetProperty("unitNote").GetString()));
        }

        // Після явного підтвердження запис доступний у контексті з походженням і достовірністю
        var approve = await h.Http.PostAsync("/api/memory/" + draftId + "/approve", null);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var ctx = await h.GetOkAsync("/api/memory/context?q=" + Uri.EscapeDataString("обліпиховий чай")))
        {
            var items = ctx.RootElement.GetProperty("items").EnumerateArray().ToList();
            var item = Assert.Single(items);
            Assert.Equal(draftId, item.GetProperty("id").GetString());
            Assert.Equal("PREFERENCE", item.GetProperty("category").GetString());
            Assert.Equal("CONFIRMED", item.GetProperty("reliability").GetString());
            Assert.Equal("web", item.GetProperty("source").GetString());
            Assert.True(item.GetProperty("estimatedTokens").GetInt32() > 0);
        }

        // У чат-відповіді використані записи пам'яті показані в meta.memoryUsed
        using (var reply = await h.PostOkAsync("/api/messages", new { text = "Що відомо про обліпиховий чай?" }))
        {
            var meta = reply.RootElement.GetProperty("assistantMessage").GetProperty("meta");
            Assert.Contains(meta.GetProperty("memoryUsed").EnumerateArray(),
                m => m.GetProperty("id").GetString() == draftId && m.GetProperty("reliability").GetString() == "CONFIRMED");
        }

        // Стани локальної LLM: не налаштована / доступна / завантаження / робота / зупинена / помилка
        var all = new[]
        {
            AiStatuses.NotConfigured, AiStatuses.Ready, AiStatuses.Loading, AiStatuses.Working,
            AiStatuses.Loaded, AiStatuses.Stopped, AiStatuses.Error
        };
        Assert.Equal(all.Length, all.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("LOADING", AiStatuses.Loading);
        Assert.Equal("WORKING", AiStatuses.Working);
        Assert.Equal("READY", AiStatuses.Ready);

        using var ai = await h.GetOkAsync("/api/ai/status");
        var status = ai.RootElement.GetProperty("status").GetString();
        Assert.Contains(status, all);
    }
}
