using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClosedXML.Excel;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Image = System.Windows.Controls.Image;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Services;

public sealed record ExcelImportIssue(int Row, string Message);

public sealed class ExcelImportDraft
{
    public required int Row { get; init; }
    public required Card Card { get; init; }
    public long ExistingId { get; init; }
}

public sealed class ExcelImportPlan
{
    public required string FilePath { get; init; }
    public List<ExcelImportDraft> Drafts { get; } = new();
    public List<ExcelImportIssue> Issues { get; } = new();
    /// <summary>已导入但需要用户留意的问题（如图片未能下载，已用原链接占位）。</summary>
    public List<ExcelImportIssue> Warnings { get; } = new();
    public string? FatalError { get; set; }
    public int NewCount => Drafts.Count(d => d.ExistingId == 0);
    public int DuplicateCount => Drafts.Count(d => d.ExistingId != 0);
}

/// <summary>
/// 飞书知识库 Excel 模板导入：一行一卡，答案支持 text / hyperlink / img JSON。
/// 图片在预览前下载或读取并嵌入 XamlPackage，正式导入不依赖原路径或网址。
/// </summary>
public static class ExcelImportService
{
    private const int MaxImageBytes = 20 * 1024 * 1024;
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>
    /// 飞书私链图片的登录凭证（浏览器 Cookie 原文）。仅对 feishu.cn / larksuite.com / larkoffice.com 域附带，
    /// 其他域一律不带，避免把凭证发给第三方站点。
    /// </summary>
    public static string FeishuCookie { get; set; } = "";

    /// <summary>最近一次导入里遇到的飞书租户域名，供连接器页自动带出。</summary>
    public static string LastFeishuHost { get; set; } = "";

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ChatSnippet/1.0 ExcelImporter");
        return client;
    }

    public static async Task<ExcelImportPlan> LoadAsync(
        string path, CardStore store, IProgress<string>? progress = null)
    {
        var plan = new ExcelImportPlan { FilePath = path };
        WorkbookData data;
        progress?.Report("正在读取 Excel 与表头…");
        try { data = await Task.Run(() => ReadWorkbook(path)); }
        catch (Exception ex)
        {
            plan.FatalError = "Excel 读取失败：" + ex.Message;
            return plan;
        }

        plan.Issues.AddRange(data.Issues);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < data.Rows.Count; i++)
        {
            var row = data.Rows[i];
            progress?.Report($"正在校验第 {row.RowNumber} 行（{i + 1}/{data.Rows.Count}）…");
            try
            {
                if (string.IsNullOrWhiteSpace(row.Title)) throw new FormatException("“问题”不能为空");
                if (string.IsNullOrWhiteSpace(row.Answer)) throw new FormatException("“答案”不能为空");
                var sourceId = row.SourceId.Trim();
                if (sourceId.Length > 200) throw new FormatException("“卡片ID”不能超过 200 个字符");
                if (sourceId.Length == 0) sourceId = AutomaticSourceId(row);
                if (seen.TryGetValue(sourceId, out var firstRow))
                    throw new FormatException($"卡片ID与第 {firstRow} 行重复：{sourceId}");
                seen.Add(sourceId, row.RowNumber);

                var blocks = ParseAnswer(row.Answer);
                var images = new Dictionary<int, byte[]>();
                for (var b = 0; b < blocks.Count; b++)
                {
                    if (blocks[b].Type != "img") continue;
                    progress?.Report($"正在准备第 {row.RowNumber} 行图片…");
                    var src = blocks[b].Src ?? "";
                    try
                    {
                        images[b] = await ReadImageBytesAsync(src, Path.GetDirectoryName(path)!);
                    }
                    catch (Exception ex)
                    {
                        // 图片取不到不丢整行：内容照常导入，图片位置放原文链接，供用户手工补图。
                        blocks[b] = new ContentBlock
                        {
                            Type = "text",
                            Content = "［图片未能下载］原链接：" + src
                        };
                        plan.Warnings.Add(new ExcelImportIssue(row.RowNumber,
                            $"{Shorten(ex.Message)}｜{Truncate(src, 120)}"));
                    }
                }

                var card = BuildRichCard(row, sourceId, blocks, images);

                // 「卡片码」可选：填了就沿用（跨环境迁移时能和飞书里的行对齐），空着则等首次上传时生成
                var code = row.Code.Trim();
                if (code.Length > 64)
                {
                    plan.Warnings.Add(new ExcelImportIssue(row.RowNumber, $"「卡片码」太长（{code.Length} 字），已改为自动生成"));
                    code = "";
                }
                if (code.Length > 0 && !seenCodes.Add(code))
                {
                    plan.Warnings.Add(new ExcelImportIssue(row.RowNumber, $"「卡片码」与前面的行重复：{code}，已改为自动生成"));
                    code = "";
                }
                card.Uid = code;

                var existing = store.FindImportMatch(card);
                plan.Drafts.Add(new ExcelImportDraft
                {
                    Row = row.RowNumber,
                    Card = card,
                    ExistingId = existing?.Id ?? 0
                });
            }
            catch (Exception ex)
            {
                plan.Issues.Add(new ExcelImportIssue(row.RowNumber, ex.Message));
            }
        }
        if (plan.Drafts.Count == 0 && plan.Issues.Count == 0)
            plan.FatalError = "工作表中没有可导入的数据行。";
        return plan;
    }

    private sealed record RawRow(
        int RowNumber, string Cat1, string Cat2, string Cat3,
        string Title, string Answer, string Keywords, string SourceId, string Code = "");

    private sealed class WorkbookData
    {
        public List<RawRow> Rows { get; } = new();
        public List<ExcelImportIssue> Issues { get; } = new();
    }

    private static WorkbookData ReadWorkbook(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("文件不存在", path);
        using var wb = new XLWorkbook(path);
        var candidates = new List<(IXLWorksheet Sheet, int HeaderRow, Dictionary<string, int> Columns)>();
        foreach (var ws in wb.Worksheets)
        {
            for (var r = 1; r <= Math.Min(10, ws.LastRowUsed()?.RowNumber() ?? 0); r++)
            {
                var columns = HeaderColumns(ws.Row(r));
                if (columns.ContainsKey("问题") && columns.ContainsKey("答案"))
                {
                    candidates.Add((ws, r, columns));
                    break;
                }
            }
        }
        if (candidates.Count == 0)
            throw new FormatException("前 10 行内找不到包含“问题”和“答案”的表头，请使用飞书知识库模板");
        if (candidates.Count > 1)
            throw new FormatException("找到多个符合模板的工作表，请只保留一个导入表");

        var (sheet, headerRow, map) = candidates[0];
        foreach (var required in new[] { "1级分类", "2级分类", "3级分类", "问题", "答案" })
            if (!map.ContainsKey(required)) throw new FormatException($"模板缺少“{required}”列");

        string Cell(IXLRow row, string name)
            => map.TryGetValue(name, out var col) ? row.Cell(col).GetString().Trim() : "";

        var result = new WorkbookData();
        var last = sheet.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var r = headerRow + 1; r <= last; r++)
        {
            var row = sheet.Row(r);
            var item = new RawRow(r, Cell(row, "1级分类"), Cell(row, "2级分类"), Cell(row, "3级分类"),
                Cell(row, "问题"), Cell(row, "答案"), Cell(row, "相似问题"), Cell(row, "卡片ID"),
                Cell(row, "卡片码"));
            if (string.IsNullOrWhiteSpace(string.Concat(item.Cat1, item.Cat2, item.Cat3,
                    item.Title, item.Answer, item.Keywords, item.SourceId, item.Code))) continue;
            result.Rows.Add(item);
        }
        return result;
    }

    private static Dictionary<string, int> HeaderColumns(IXLRow row)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in row.CellsUsed())
        {
            var name = cell.GetString().Trim().Replace(" ", "").Replace("　", "");
            if (name.Equals("source_id", StringComparison.OrdinalIgnoreCase)
                || name.Equals("SourceId", StringComparison.OrdinalIgnoreCase)) name = "卡片ID";
            if (!result.ContainsKey(name)) result[name] = cell.Address.ColumnNumber;
        }
        return result;
    }

    private static string AutomaticSourceId(RawRow row)
    {
        var key = string.Join('\n', row.Cat1, row.Cat2, row.Cat3, row.Title);
        return "excel-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant();
    }

    private static List<ContentBlock> ParseAnswer(string answer)
    {
        var text = answer.Trim();
        if (!text.StartsWith('[') && !text.StartsWith('{'))
            return new List<ContentBlock> { new() { Type = "text", Content = answer } };

        using var json = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 16
        });
        var elements = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement.EnumerateArray().ToList()
            : json.RootElement.ValueKind == JsonValueKind.Object
                ? new List<JsonElement> { json.RootElement.Clone() }
                : throw new FormatException("答案 JSON 必须是对象或对象数组");
        if (elements.Count == 0) throw new FormatException("答案 JSON 数组不能为空");

        var blocks = new List<ContentBlock>();
        foreach (var item in elements)
        {
            var type = Property(item, "type")?.GetString()?.Trim().ToLowerInvariant()
                       ?? throw new FormatException("答案 JSON 缺少 type");
            switch (type)
            {
                case "text":
                    blocks.Add(new ContentBlock
                    {
                        Type = "text",
                        Content = StringProperty(item, "content") ?? ""
                    });
                    break;
                case "hyperlink":
                    var display = StringProperty(item, "text") ?? StringProperty(item, "content") ?? "";
                    var url = StringProperty(item, "url") ?? "";
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        throw new FormatException($"超链接地址无效：{url}");
                    if (string.IsNullOrWhiteSpace(display)) display = url;
                    blocks.Add(new ContentBlock { Type = "hyperlink", Text = display, Url = url });
                    break;
                case "img":
                    var src = StringProperty(item, "src") ?? "";
                    if (string.IsNullOrWhiteSpace(src)) throw new FormatException("图片块缺少 src");
                    blocks.Add(new ContentBlock
                    {
                        Type = "img",
                        Src = src,
                        Width = NumberProperty(item, "width"),
                        Height = NumberProperty(item, "height")
                    });
                    break;
                default:
                    throw new FormatException($"不支持的答案块类型：{type}；仅支持 text、hyperlink、img");
            }
        }
        return blocks;
    }

    private static JsonElement? Property(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in item.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return null;
    }

    private static string? StringProperty(JsonElement item, string name)
        => Property(item, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static double NumberProperty(JsonElement item, string name)
        => Property(item, name) is { ValueKind: JsonValueKind.Number } value
           && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : 0;

    private static async Task<byte[]> ReadImageBytesAsync(string src, string baseDir)
    {
        byte[] bytes;
        if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',');
            if (comma < 0 || !src[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("图片 data URI 必须使用 base64");
            bytes = Convert.FromBase64String(src[(comma + 1)..]);
        }
        else if (Uri.TryCreate(src, UriKind.Absolute, out var uri)
                 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            bytes = await DownloadAsync(uri);
        }
        else
        {
            var local = src;
            if (Uri.TryCreate(src, UriKind.Absolute, out var fileUri) && fileUri.IsFile) local = fileUri.LocalPath;
            else if (!Path.IsPathRooted(local)) local = Path.Combine(baseDir, local);
            local = Path.GetFullPath(local);
            if (!File.Exists(local)) throw new FileNotFoundException($"图片不存在：{local}");
            if (new FileInfo(local).Length > MaxImageBytes) throw new InvalidDataException("单张图片不能超过 20MB");
            bytes = await File.ReadAllBytesAsync(local);
        }
        if (bytes.Length == 0) throw new InvalidDataException("图片内容为空");
        if (bytes.Length > MaxImageBytes) throw new InvalidDataException("单张图片不能超过 20MB");
        return bytes;
    }

    private static async Task<byte[]> DownloadAsync(Uri uri)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var cookie = NormalizeCookie(FeishuCookie);
        if (IsFeishuHost(uri))
        {
            LastFeishuHost = uri.Host;
            if (cookie.Length > 0)
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
                request.Headers.TryAddWithoutValidation("Referer", uri.Scheme + "://" + uri.Host + "/");
            }
        }
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode && response.StatusCode == System.Net.HttpStatusCode.Unauthorized && IsFeishuHost(uri))
            throw new UnauthorizedAccessException(cookie.Length == 0
                ? "飞书图片需要登录凭证（HTTP 401）；请在「设置 → 数据 → 飞书图片认证」粘贴浏览器 Cookie 后重试"
                : "飞书图片认证失败（HTTP 401）；Cookie 可能已过期，请重新复制后重试");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxImageBytes)
            throw new InvalidDataException("网络图片不能超过 20MB");
        await using var input = await response.Content.ReadAsStreamAsync();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            if (output.Length + read > MaxImageBytes) throw new InvalidDataException("网络图片不能超过 20MB");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    /// <summary>去掉用户可能一起复制的「Cookie:」前缀与首尾空白。</summary>
    public static string NormalizeCookie(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase)) text = text[7..].Trim();
        return text.Replace("\r", "").Replace("\n", "");
    }

    /// <summary>该地址的请求是否会被附带飞书 Cookie（仅飞书域且有凭证时为 true）。</summary>
    public static bool WillAttachCookie(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
           && IsFeishuHost(uri)
           && NormalizeCookie(FeishuCookie).Length > 0;

    private static bool IsFeishuHost(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return host == "feishu.cn" || host.EndsWith(".feishu.cn")
            || host == "larksuite.com" || host.EndsWith(".larksuite.com")
            || host == "larkoffice.com" || host.EndsWith(".larkoffice.com");
    }

    private static string Shorten(string message)
    {
        var text = (message ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        return Truncate(text, 180);
    }

    private static string Truncate(string text, int max)
        => (text ?? "").Length <= max ? (text ?? "") : (text ?? "")[..max] + "…";

    private static Card BuildRichCard(
        RawRow row, string sourceId, List<ContentBlock> blocks, Dictionary<int, byte[]> images)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13,
            TextAlignment = TextAlignment.Left
        };
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            switch (block.Type)
            {
                case "text":
                    doc.Blocks.Add(new Paragraph(new Run(block.Content ?? "")));
                    break;
                case "hyperlink":
                    var link = new Hyperlink(new Run(block.Text ?? block.Url ?? ""))
                    {
                        NavigateUri = new Uri(block.Url!, UriKind.Absolute),
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0563C1")),
                        TextDecorations = TextDecorations.Underline
                    };
                    doc.Blocks.Add(new Paragraph(link));
                    break;
                case "img":
                    var bitmap = DecodeImage(images[i]);
                    var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                    SetImageSize(image, bitmap, block.Width, block.Height);
                    doc.Blocks.Add(new Paragraph(new InlineUIContainer(image)));
                    break;
            }
        }
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run("")));

        return new Card
        {
            SourceId = sourceId,
            Title = row.Title,
            Cat1 = row.Cat1,
            Cat2 = row.Cat2,
            Cat3 = row.Cat3,
            KeywordsRaw = row.Keywords.Replace("\r", ""),
            RichXaml = RichTextConverter.Serialize(doc),
            PlainText = RichTextConverter.ToPlainText(doc),
            Blocks = new List<ContentBlock>()
        };
    }

    private static BitmapImage DecodeImage(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 50_000_000)
                throw new InvalidDataException("图片像素过大，请缩小后导入");
            return bitmap;
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("图片格式无法识别或文件已损坏", ex);
        }
    }

    private static void SetImageSize(Image image, BitmapImage bitmap, double requestedWidth, double requestedHeight)
    {
        var width = requestedWidth > 0 ? requestedWidth : bitmap.PixelWidth;
        var height = requestedHeight > 0 ? requestedHeight : bitmap.PixelHeight;
        if (requestedWidth > 0 && requestedHeight <= 0) height = width * bitmap.PixelHeight / bitmap.PixelWidth;
        if (requestedHeight > 0 && requestedWidth <= 0) width = height * bitmap.PixelWidth / bitmap.PixelHeight;
        const double maxWidth = 640;
        if (width > maxWidth)
        {
            height *= maxWidth / width;
            width = maxWidth;
        }
        image.Width = Math.Max(1, width);
        image.Height = Math.Max(1, height);
    }
}
