using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Image = System.Windows.Controls.Image;
using FontFamily = System.Windows.Media.FontFamily;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ChatSnippet.Services;

/// <summary>
/// 卡片正文的「正文JSON」结构（v2）。
/// 上传：把卡片的段落/链接/图片/强调整理成结构化 JSON，飞书表里既能人读也能回读还原。
/// 回读：优先按 JSON 还原成图文卡（段落、链接、图片本地化）；没有 JSON 时退回纯文本。
/// 富文本的原样式包（字体/字号/颜色）不跨端搬运，只保留结构：段落、列表、加粗/斜体/下划线/删除线、链接、图片。
/// </summary>
public static class FeishuCardJson
{
    public const int Version = 3;

    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    public sealed class JsonBlock
    {
        public string t { get; set; } = "text";     // text / link / img
        public string? c { get; set; }              // text 正文
        public string? text { get; set; }           // link 显示文字
        public string? url { get; set; }            // link 地址 / img 远端地址
        public string? src { get; set; }            // img 本地路径
        public string? name { get; set; }           // img 文件名
        public string? token { get; set; }          // img 飞书 file_token
        public int p { get; set; } = -1;            // img 所在段落序号（-1 = 不属于某段，排在末尾）
        public double w { get; set; }
        public double h { get; set; }
    }

    public sealed class JsonRun
    {
        public string t { get; set; } = "";
        public bool b { get; set; }
        public bool i { get; set; }
        public bool u { get; set; }
        public bool s { get; set; }
        public string? link { get; set; }
        /// <summary>字号（pt）。0 = 用文档默认，仅在有自定义字号时写</summary>
        public double sz { get; set; }
        /// <summary>字色 #RRGGBB，空 = 默认黑</summary>
        public string? fg { get; set; }
        /// <summary>文字底色 #RRGGBB（高亮），空 = 无</summary>
        public string? bg { get; set; }
        /// <summary>字体系列（如 Consolas），空 = 用文档默认字体</summary>
        public string? ff { get; set; }
    }

    public sealed class JsonPara
    {
        public string? list { get; set; }            // bullet / number
        public List<JsonRun> runs { get; set; } = new();
        public int ims { get; set; }                 // 这一段里内嵌了几张图（按文档顺序取 images）
        /// <summary>段内顺序（v3）：文字与图片交错时的真实次序；没有该字段就按「先文字后图」还原</summary>
        public List<JsonPiece>? pieces { get; set; }
    }

    /// <summary>段落里的一小片：文字段 或 图片（图只用宽高，本体在 blocks 里按文档顺序对号）</summary>
    public sealed class JsonPiece
    {
        public string k { get; set; } = "run";       // run / img
        public JsonRun? run { get; set; }
        public double w { get; set; }
        public double h { get; set; }
    }

    public sealed class JsonDoc
    {
        public int v { get; set; } = Version;
        public string uid { get; set; } = "";
        public string type { get; set; } = "text";   // text / rich / image
        public string title { get; set; } = "";
        public string plain { get; set; } = "";
        public List<JsonBlock> blocks { get; set; } = new();
        public List<JsonPara>? rich { get; set; }
    }

    /// <summary>从富文本包里抽出来的一张图：本地路径 + 编辑器里设的显示宽高（0 = 用图片原始像素）</summary>
    public sealed class ImageRef
    {
        public string Path { get; set; } = "";
        public double W { get; set; }
        public double H { get; set; }
    }

    /// <summary>把卡片整理成待上传的 JSON；富文本内嵌图片会被抽出来落到 assets 里一起上传</summary>
    public static JsonDoc Build(Card card, string assetsDir)
    {
        var doc = new JsonDoc
        {
            uid = card.Uid,
            title = card.Title,
            plain = string.IsNullOrWhiteSpace(card.PlainText) ? card.FullPreviewText : card.PlainText,
            type = card.TypeIsRich ? "rich" : card.HasImage ? "image" : "text"
        };

        foreach (var b in card.Blocks)
        {
            switch (b.Type)
            {
                case "img":
                    if (string.IsNullOrWhiteSpace(b.Src)) break;
                    doc.blocks.Add(new JsonBlock
                    {
                        t = "img",
                        src = b.Src,
                        name = Path.GetFileName(b.Src),
                        w = b.Width,
                        h = b.Height
                    });
                    break;
                case "hyperlink":
                    doc.blocks.Add(new JsonBlock { t = "link", text = b.Text ?? "", url = b.Url ?? "" });
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(b.Content))
                        doc.blocks.Add(new JsonBlock { t = "text", c = b.Content });
                    break;
            }
        }

        if (card.TypeIsRich)
        {
            var (paras, images) = ParseRich(card.RichXaml, assetsDir);
            if (paras.Count > 0) doc.rich = paras;
            // 图片按「第几段里的第几张」记录，回读时才能插回原来的位置，而不是统统堆到末尾
            var imgIdx = 0;
            for (var pi = 0; pi < paras.Count && imgIdx < images.Count; pi++)
            {
                var take = paras[pi].ims;
                for (var k = 0; k < take && imgIdx < images.Count; k++, imgIdx++)
                {
                    var img = images[imgIdx];
                    doc.blocks.Add(new JsonBlock
                    {
                        t = "img", p = pi, src = img.Path, name = Path.GetFileName(img.Path),
                        w = img.W, h = img.H
                    });
                }
            }
            for (; imgIdx < images.Count; imgIdx++)
            {
                var img = images[imgIdx];
                doc.blocks.Add(new JsonBlock
                {
                    t = "img", p = -1, src = img.Path, name = Path.GetFileName(img.Path),
                    w = img.W, h = img.H
                });
            }
        }

        return doc;
    }

    public static string Serialize(JsonDoc doc)
        => JsonSerializer.Serialize(doc, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        });

    /// <summary>
    /// 回读 JSON：文本/链接按原顺序还原；图片先按 token/文件名占位，等附件下载完再把本地路径填进去，
    /// 这样图片还在原文的位置上，不会全堆到末尾。富文本卡按「段落 + 段内图片」重建。
    /// </summary>
    public static (List<ContentBlock> Blocks, string Plain) Parse(string? json) => ParseEx(json, out _);

    /// <summary>同 Parse，另外带回「图片块 → 所在段落号」，回读重建富文本时按段号把图插回原位</summary>
    public static (List<ContentBlock> Blocks, string Plain) ParseEx(string? json, out List<(int Para, ContentBlock Block)> images)
    {
        images = new List<(int Para, ContentBlock Block)>();
        var ordered = new List<ContentBlock>();
        if (string.IsNullOrWhiteSpace(json)) return (ordered, "");
        try
        {
            using var jd = JsonDocument.Parse(json);
            var root = jd.RootElement;
            var plain = root.TryGetProperty("plain", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
            var imgMeta = new List<(int Para, ContentBlock Block)>();
            images = imgMeta;

            if (root.TryGetProperty("blocks", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var type = Str(item, "t");
                    if (type == "img")
                    {
                        // 图片本体走附件字段（跨端能拿到），JSON 里的 src 是上传那台机器的本地路径，回读时不用
                        var remote = Str(item, "url");
                        var token = Str(item, "token");
                        var name = Str(item, "name");
                        ContentBlock cb;
                        if (remote.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            || remote.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                            cb = new ContentBlock { Type = "img", Src = remote };
                        else if (token.Length > 0 || name.Length > 0)
                            cb = new ContentBlock { Type = "img", Token = token, Name = name }; // 占位，等附件填 Src
                        else
                            continue;   // 既没有地址也没有 token，这张图还原不了
                        ordered.Add(cb);
                        var para = item.TryGetProperty("p", out var pv) && pv.ValueKind == JsonValueKind.Number ? pv.GetInt32() : -1;
                        imgMeta.Add((para, cb));
                    }
                    else if (type == "link")
                        ordered.Add(new ContentBlock { Type = "hyperlink", Text = Str(item, "text"), Url = Str(item, "url") });
                    else
                    {
                        var text = Str(item, "c");
                        if (text.Length > 0) ordered.Add(new ContentBlock { Type = "text", Content = text });
                    }
                }
            }

            // 富文本卡：文字在 rich 里，图片在 blocks 里带「第几段」，按段号插回原处
            if (root.TryGetProperty("rich", out var rich) && rich.ValueKind == JsonValueKind.Array)
            {
                var buckets = new Dictionary<int, List<ContentBlock>>();
                var tail = new List<ContentBlock>();
                foreach (var (para, blk) in imgMeta)
                {
                    if (para < 0) { tail.Add(blk); continue; }
                    if (!buckets.TryGetValue(para, out var list)) buckets[para] = list = new List<ContentBlock>();
                    list.Add(blk);
                }
                var rebuilt = new List<ContentBlock>();
                var pi = 0;
                foreach (var para in rich.EnumerateArray())
                {
                    var line = FlattenPara(para);
                    if (line.Length > 0) rebuilt.Add(new ContentBlock { Type = "text", Content = line });
                    if (buckets.TryGetValue(pi, out var list)) rebuilt.AddRange(list);
                    pi++;
                }
                rebuilt.AddRange(tail);
                if (rebuilt.Any(b => b.Type == "text")) ordered = rebuilt;
            }

            if (ordered.Count == 0 && plain.Length > 0)
                ordered.Add(new ContentBlock { Type = "text", Content = plain });
            return (ordered, plain);
        }
        catch
        {
            return (ordered, "");
        }
    }

    /// <summary>段落 → 带 Markdown 强调记号的一行文字（加粗 **、斜体 *、下划线 __、链接 [文字](地址)）</summary>
    private static string FlattenPara(JsonElement para)
    {
        var sb = new System.Text.StringBuilder();
        if (para.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            // 先把格式相同、地址相同的相邻 run 合并，否则会拼出 **A****B** 这种双重记号
            var merged = new List<JsonRun>();
            foreach (var run in runs.EnumerateArray())
            {
                var t = Str(run, "t");
                if (t.Length == 0) continue;
                var item = new JsonRun
                {
                    t = t,
                    b = Flag(run, "b"),
                    i = Flag(run, "i"),
                    u = Flag(run, "u"),
                    s = Flag(run, "s"),
                    link = Str(run, "link")
                };
                if (merged.Count > 0)
                {
                    var last = merged[^1];
                    if (last.b == item.b && last.i == item.i && last.u == item.u && last.s == item.s && last.link == item.link)
                    {
                        last.t += item.t;
                        continue;
                    }
                }
                merged.Add(item);
            }

            foreach (var run in merged)
            {
                var t = run.t;
                if (t.Length == 0) continue;
                if (run.b == true) t = "**" + t + "**";
                if (run.i == true) t = "*" + t + "*";
                if (run.u == true) t = "__" + t + "__";
                if (run.s == true) t = "~~" + t + "~~";
                if (!string.IsNullOrEmpty(run.link)) t = $"[{t}]({run.link})";
                sb.Append(t);
            }
        }
        var line = sb.ToString();
        var list = Str(para, "list");
        if (list == "bullet") line = "• " + line;
        else if (list == "number") line = "1. " + line;  // 有序列表统一写 "1. "，回读时由 List 自动编号
        return line;
    }

    private static string Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Flag(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // ================= 富文本包 → 结构化段落 =================

    /// <summary>解析 XamlPackage：返回段落结构与抽出来的内嵌图片（已写入 assets）</summary>
    public static (List<JsonPara> Paras, List<ImageRef> images) ParseRich(string? richXaml, string assetsDir)
    {
        var paras = new List<JsonPara>();
        var images = new List<ImageRef>();
        if (string.IsNullOrWhiteSpace(richXaml)) return (paras, images);

        try
        {
            using var ms = new MemoryStream(Convert.FromBase64String(richXaml));
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var docEntry = zip.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("Document.xaml", StringComparison.OrdinalIgnoreCase));
            if (docEntry == null) return (paras, images);

            string xaml;
            using (var reader = new StreamReader(docEntry.Open(), System.Text.Encoding.UTF8))
                xaml = reader.ReadToEnd();

            var imageMap = ExtractImages(zip, assetsDir);
            var root = XDocument.Parse(xaml).Root;
            if (root == null) return (paras, images);
            WalkContainer(root, paras, imageMap, images, null);
        }
        catch { /* 富文本解析失败就当没结构，正文还走纯文本 */ }
        return (paras, images);
    }

    private static Dictionary<string, string> ExtractImages(ZipArchive zip, string assetsDir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Directory.CreateDirectory(assetsDir);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                var ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp")) continue;

                // 用内容哈希做文件名：不同卡片的图不会再撞同一个文件名（以前固定叫 feishu-rich-Image1.bmp，
                // assets 里若有同名旧图就不再落盘，结果上传出去的是别的卡片的图）
                byte[] bytes;
                using (var input = entry.Open())
                using (var ms2 = new MemoryStream())
                {
                    input.CopyTo(ms2);
                    bytes = ms2.ToArray();
                }
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
                    .Substring(0, 16).ToLowerInvariant();
                var fileName = "feishu-" + hash + ext;
                var path = Path.Combine(assetsDir, fileName);
                if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
                map[name] = path;
                map[Path.GetFileName(name)] = path;
            }
        }
        catch { /* 抽不出来就少几张图 */ }
        return map;
    }

    private static void WalkContainer(XElement node, List<JsonPara> paras, Dictionary<string, string> imageMap,
        List<ImageRef> images, string? listKind)
    {
        foreach (var child in node.Elements())
        {
            var name = child.Name.LocalName;
            switch (name)
            {
                case "Paragraph":
                    {
                        var para = new JsonPara { list = listKind };
                        // 段落上直接设的样式（字体/字号/字色/加粗）也要带进 run，否则整段格式丢掉
                        WalkInlines(child, para, imageMap, images,
                            IsBold(child), IsItalic(child),
                            IsUnderline(child), IsStrike(child), null,
                            ParseLength(child.Attribute("FontSize")?.Value),
                            ColorHex(child.Attribute("Foreground")?.Value),
                            ColorHex(child.Attribute("Background")?.Value),
                            FamilyName(child.Attribute("FontFamily")?.Value));
                        // 只有图没有字的段落也要留（否则段的图会被挤到末尾）
                        if (para.runs.Count > 0 || para.ims > 0) paras.Add(para);
                        break;
                    }
                case "List":
                    {
                        // 有序/无序看 List 自己的 MarkerStyle；以前一律当 number，ListItem 又改回 bullet，编号就丢了
                        var marker = child.Attribute("MarkerStyle")?.Value ?? "";
                        var kind = marker.Contains("Decimal", StringComparison.OrdinalIgnoreCase)
                                   || marker.Contains("Number", StringComparison.OrdinalIgnoreCase)
                                   || marker.Contains("LowerLatin", StringComparison.OrdinalIgnoreCase)
                                   || marker.Contains("UpperLatin", StringComparison.OrdinalIgnoreCase)
                                   || marker.Contains("LowerRoman", StringComparison.OrdinalIgnoreCase)
                                   || marker.Contains("UpperRoman", StringComparison.OrdinalIgnoreCase)
                            ? "number"
                            : "bullet";
                        WalkContainer(child, paras, imageMap, images, kind);
                        break;
                    }
                case "ListItem":
                    WalkContainer(child, paras, imageMap, images, listKind);
                    break;
                case "Section":
                case "Table":
                case "TableRowGroup":
                case "TableRow":
                case "TableCell":
                    WalkContainer(child, paras, imageMap, images, listKind);
                    break;
                case "BlockUIContainer":
                    {
                        // 独立成块的图片（编辑器里插入的图多是这种）：单独给它一个「只有图」的段落，
                        // 否则图片拿不到段落号，上传时只能标 p=-1，回读时全被堆到末尾
                        var imgPara = new JsonPara { list = listKind };
                        foreach (var img in child.Descendants().Where(d => d.Name.LocalName == "Image"))
                        {
                            var blockImg = AddImage(img, images, imageMap);
                            if (blockImg == null) continue;
                            imgPara.ims++;
                            // 独立成块的图也写进 pieces，否则回读时这一段「有图没顺序」，二次上传 JSON 就变样
                            (imgPara.pieces ??= new List<JsonPiece>()).Add(new JsonPiece { k = "img", w = blockImg.W, h = blockImg.H });
                        }
                        if (imgPara.ims > 0) paras.Add(imgPara);
                        else WalkContainer(child, paras, imageMap, images, listKind);
                        break;
                    }
                case "Image":
                    AddImage(child, images, imageMap);
                    break;
            }
        }
    }

    /// <summary>把 XamlPackage 里的这张图落到 assets，返回带显示宽高的引用（同一张图重复出现也各自登记，便于对上段落位置）</summary>
    private static ImageRef? AddImage(XElement image, List<ImageRef> images, Dictionary<string, string> imageMap)
    {
        var src = image.Attribute("Source")?.Value;
        if (string.IsNullOrWhiteSpace(src))
        {
            // XamlPackage 里的写法是 <Image><Image.Source><BitmapImage UriSource="./Image1.jpeg"/></Image.Source></Image>
            var bmp = image.Descendants()
                .FirstOrDefault(d => d.Name.LocalName is "BitmapImage" or "BitmapFrame");
            src = bmp?.Attribute("UriSource")?.Value ?? bmp?.Attribute("BaseUri")?.Value;
        }
        if (string.IsNullOrWhiteSpace(src)) return null;
        imageMap.TryGetValue(src.TrimStart('/', '.'), out var mapped);
        mapped ??= imageMap.TryGetValue(Path.GetFileName(src), out var byName) ? byName : null;
        if (mapped == null) return null;
        var reference = new ImageRef
        {
            Path = mapped,
            W = ParseLength(image.Attribute("Width")?.Value),
            H = ParseLength(image.Attribute("Height")?.Value)
        };
        images.Add(reference);
        return reference;
    }

    /// <summary>读 XAML 里的宽高（"320"、"320.5"、"320px" 都认），读不出给 0</summary>
    private static double ParseLength(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var s = raw.Trim().Replace("px", "", StringComparison.OrdinalIgnoreCase);
        return double.TryParse(s, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 0;
    }

    private static void WalkInlines(XElement node, JsonPara para, Dictionary<string, string> imageMap, List<ImageRef> images,
        bool bold = false, bool italic = false, bool underline = false, bool strike = false, string? link = null,
        double size = 0, string? fg = null, string? bg = null, string? font = null)
    {
        // 段内顺序：文字和图交错时也要按原样记下来（pieces），否则回读图会被挤到段尾
        void AddRunPiece(JsonRun r)
        {
            para.runs.Add(r);
            (para.pieces ??= new List<JsonPiece>()).Add(new JsonPiece { k = "run", run = r });
        }
        void AddImagePiece(ImageRef r)
        {
            para.ims++;
            (para.pieces ??= new List<JsonPiece>()).Add(new JsonPiece { k = "img", w = r.W, h = r.H });
        }

        foreach (var child in node.Nodes())
        {
            if (child is XText raw)
            {
                var rawText = raw.Value;
                if (rawText.Length > 0 && rawText.Trim().Length > 0 || (para.runs.Count > 0 && rawText.Length > 0))
                    AddRunPiece(new JsonRun
                    {
                        t = rawText, b = bold, i = italic, u = underline, s = strike, link = link,
                        sz = size, fg = fg, bg = bg, ff = font
                    });
                continue;
            }
            if (child is not XElement el) continue;

            var name = el.Name.LocalName;
            var b = bold || IsBold(el);
            var i = italic || IsItalic(el);
            var textDeco = el.Attribute("TextDecorations")?.Value ?? "";
            var u = underline || textDeco.Contains("Underline", StringComparison.OrdinalIgnoreCase);
            var s = strike || textDeco.Contains("Strikethrough", StringComparison.OrdinalIgnoreCase);
            // 字体/字号/字色/底色逐层继承：Span 上设的样式要带到里面的 Run
            var ownSize = ParseLength(el.Attribute("FontSize")?.Value);
            var sz = ownSize > 0 ? ownSize : size;
            var c = ColorHex(el.Attribute("Foreground")?.Value) ?? fg;
            var g = ColorHex(el.Attribute("Background")?.Value) ?? bg;
            var f = FamilyName(el.Attribute("FontFamily")?.Value) ?? font;

            switch (name)
            {
                case "Run":
                    {
                        // 富文本文档里的 Run 多为元素内容 <Run>文字</Run>，不是 Text 属性
                        var text = el.Attribute("Text")?.Value;
                        if (string.IsNullOrEmpty(text))
                            text = string.Concat(el.Nodes().OfType<XText>().Select(t => t.Value));
                        if (!string.IsNullOrEmpty(text))
                            AddRunPiece(new JsonRun
                            {
                                t = text!, b = b, i = i, u = u || IsUnderline(el), s = s || IsStrike(el), link = link,
                                sz = sz, fg = c, bg = g, ff = f
                            });
                        break;
                    }
                case "Hyperlink":
                    {
                        var nav = el.Attribute("NavigateUri")?.Value ?? "";
                        WalkInlines(el, para, imageMap, images, b, i, u, s, nav.Length > 0 ? nav : link, sz, c, g, f);
                        break;
                    }
                case "Span":
                case "Bold":
                case "Italic":
                case "Underline":
                    WalkInlines(el, para, imageMap, images, b, i, u, s, link, sz, c, g, f);
                    break;
                case "InlineUIContainer":
                    foreach (var img in el.Descendants().Where(d => d.Name.LocalName == "Image"))
                    {
                        var inlineRef = AddImage(img, images, imageMap);
                        if (inlineRef != null) AddImagePiece(inlineRef);
                    }
                    break;
                case "Image":
                    {
                        var blockRef = AddImage(el, images, imageMap);
                        if (blockRef != null) AddImagePiece(blockRef);
                        break;
                    }
                case "LineBreak":
                    AddRunPiece(new JsonRun
                    {
                        t = "\n", b = bold, i = italic, u = underline, s = strike, link = link, sz = size, fg = fg, bg = bg, ff = font
                    });
                    break;
                default:
                    WalkInlines(el, para, imageMap, images, b, i, u, s, link, sz, c, g, f);
                    break;
            }
        }
    }

    /// <summary>XAML 颜色（#AARRGGBB / #RRGGBB / 具名色）→ #RRGGBB；读不出返回 null</summary>
    private static string? ColorHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (!s.StartsWith("#", StringComparison.Ordinal))
            return s.Equals("Black", StringComparison.OrdinalIgnoreCase) ? null : s;
        var hex = s[1..];
        if (hex.Length == 8) return "#" + hex[2..];
        if (hex.Length == 6) return "#" + hex;
        if (hex.Length == 4) return "#" + hex[1..];
        return null;
    }

    /// <summary>XAML 字体系列（"Consolas"、"Consolas, Global User Interface"）→ 第一个字体名；读不出返回 null</summary>
    private static string? FamilyName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var first = raw.Split(',')[0].Trim().Trim('"', '\'');
        return first.Length > 0 ? first : null;
    }

    private static bool IsBold(XElement el)
    {
        var weight = el.Attribute("FontWeight")?.Value ?? "";
        return weight.Contains("Bold", StringComparison.OrdinalIgnoreCase)
               || weight.Contains("SemiBold", StringComparison.OrdinalIgnoreCase)
               || weight.Contains("Black", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsItalic(XElement el)
    {
        var style = el.Attribute("FontStyle")?.Value ?? "";
        return style.Contains("Italic", StringComparison.OrdinalIgnoreCase)
               || style.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnderline(XElement el)
        => (el.Attribute("TextDecorations")?.Value ?? "").Contains("Underline", StringComparison.OrdinalIgnoreCase);

    private static bool IsStrike(XElement el)
        => (el.Attribute("TextDecorations")?.Value ?? "").Contains("Strikethrough", StringComparison.OrdinalIgnoreCase);

    // ================= 回读：按 JSON 重建富文本包 =================

    /// <summary>
    /// 把「正文JSON」还原成富文本包（XamlPackage，base64）。
    /// 段落、字号、字色、底色、加粗/斜体/下划线/删除线、链接、有序/无序列表、段内文字与图片的先后顺序都按 JSON 还原，
    /// 这样从飞书拉回来的卡在本机也是带格式的，再上传一次结构不变（幂等）。
    /// </summary>
    public static string? RebuildRich(string? json, IReadOnlyList<(int Para, ContentBlock Block)> images)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var jd = JsonDocument.Parse(json);
            var root = jd.RootElement;
            if (!root.TryGetProperty("rich", out var rich) || rich.ValueKind != JsonValueKind.Array) return null;
            if (rich.GetArrayLength() == 0) return null;

            // 图片按段号分组；只认能读到的本地文件
            var buckets = new Dictionary<int, List<ImageRef>>();
            var tail = new List<ImageRef>();
            if (images != null)
            {
                foreach (var (para, block) in images)
                {
                    if (block.Type != "img" || string.IsNullOrWhiteSpace(block.Src) || !File.Exists(block.Src)) continue;
                    var imgRef = new ImageRef { Path = block.Src!, W = block.Width, H = block.Height };
                    if (para < 0)
                    {
                        tail.Add(imgRef);
                        continue;
                    }
                    if (!buckets.TryGetValue(para, out var list)) buckets[para] = list = new List<ImageRef>();
                    list.Add(imgRef);
                }
            }

            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 13,
                PagePadding = new Thickness(0),
                // 自动行高：固定 22 会挤压段内图片，窗口缩放时还可能造成异常重叠
                LineHeight = double.NaN
            };

            var pi = 0;
            System.Windows.Documents.List? docList = null;
            string? listKind = null;
            foreach (var para in rich.EnumerateArray())
            {
                var kind = Str(para, "list");
                buckets.TryGetValue(pi, out var paraImages);
                var queue = paraImages ?? new List<ImageRef>();

                Paragraph target;
                if (kind is "bullet" or "number")
                {
                    if (docList == null || listKind != kind)
                    {
                        docList = new System.Windows.Documents.List
                        {
                            MarkerStyle = kind == "number" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                            Margin = new Thickness(0, 0, 0, 6),
                            Padding = new Thickness(22, 0, 0, 0)
                        };
                        doc.Blocks.Add(docList);
                        listKind = kind;
                    }
                    target = new Paragraph { Margin = new Thickness(0) };
                    docList.ListItems.Add(new ListItem(target));
                }
                else
                {
                    docList = null;
                    listKind = null;
                    target = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
                    doc.Blocks.Add(target);
                }

                FillParagraph(target, para, queue);
                pi++;
            }

            foreach (var imgRef in tail)
            {
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
                p.Inlines.Add(MakeImage(imgRef));
                doc.Blocks.Add(p);
            }

            return RichTextConverter.Serialize(doc);
        }
        catch { return null; }
    }

    private static void FillParagraph(Paragraph target, JsonElement para, List<ImageRef> images)
    {
        var imgIdx = 0;
        // 有 pieces 就按段内真实顺序还原（文字/图片交错）；老的 JSON 没 pieces，就先文字后图
        if (para.TryGetProperty("pieces", out var pieces) && pieces.ValueKind == JsonValueKind.Array)
        {
            foreach (var piece in pieces.EnumerateArray())
            {
                if (Str(piece, "k") == "img")
                {
                    if (imgIdx < images.Count) target.Inlines.Add(MakeImage(images[imgIdx++]));
                    continue;
                }
                if (piece.TryGetProperty("run", out var runEl)) AddRun(target.Inlines, runEl);
            }
            while (imgIdx < images.Count) target.Inlines.Add(MakeImage(images[imgIdx++]));
            return;
        }

        if (para.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            foreach (var run in runs.EnumerateArray())
                AddRun(target.Inlines, run);
        while (imgIdx < images.Count) target.Inlines.Add(MakeImage(images[imgIdx++]));
    }

    /// <summary>一条 run → Inline（字号/字色/底色/加粗斜体下划线删除线/链接；文本里的 \n 拆成换行）</summary>
    private static void AddRun(InlineCollection inlines, JsonElement run)
    {
        var text = Str(run, "t");
        if (text.Length == 0) return;
        var link = Str(run, "link");
        var bold = Flag(run, "b");
        var italic = Flag(run, "i");
        var underline = Flag(run, "u");
        var strike = Flag(run, "s");
        var size = Num(run, "sz");
        var fg = Str(run, "fg");
        var bg = Str(run, "bg");
        var ff = Str(run, "ff");

        var segments = text.Split('\n');
        for (var si = 0; si < segments.Length; si++)
        {
            if (si > 0) inlines.Add(new LineBreak());
            var seg = segments[si];
            if (seg.Length == 0) continue;
            var piece = new Run(seg);
            if (bold) piece.FontWeight = FontWeights.Bold;
            if (italic) piece.FontStyle = FontStyles.Italic;
            if (underline || strike)
            {
                var deco = new TextDecorationCollection();
                if (underline) deco.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
                if (strike) deco.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
                piece.TextDecorations = deco;
            }
            if (size > 0) piece.FontSize = size;
            if (ff.Length > 0)
            {
                try { piece.FontFamily = new FontFamily(ff); } catch { /* 字体不存在就退回默认 */ }
            }
            var fgBrush = BrushOf(fg);
            if (fgBrush != null) piece.Foreground = fgBrush;
            var bgBrush = BrushOf(bg);
            if (bgBrush != null) piece.Background = bgBrush;

            if (link.Length > 0 && Uri.TryCreate(link, UriKind.Absolute, out var uri))
                inlines.Add(new Hyperlink(piece) { NavigateUri = uri });
            else
                inlines.Add(piece);
        }
    }

    private static InlineUIContainer MakeImage(ImageRef image)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(image.Path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        var w = image.W > 0 ? image.W : bmp.PixelWidth;
        var h = image.H > 0 ? image.H : bmp.PixelHeight;
        // 没记宽高的老图按不超过 480 显示，免得整段被一张大图撑爆
        if (image.W <= 0 && image.H <= 0 && w > 480)
        {
            h = h * 480 / w;
            w = 480;
        }
        var img = new Image
        {
            Source = bmp,
            Width = w,
            Height = h,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 2, 2, 2)
        };
        return new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Center };
    }

    private static double Num(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static System.Windows.Media.Brush? BrushOf(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return null; }
    }
}



