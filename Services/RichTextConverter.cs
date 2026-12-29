using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Services;

/// <summary>
/// FlowDocument 序列化（XamlPackage，图片内嵌）与 RTF 转换。
/// 转出的 RTF 由 WinForms RichTextBox 装载后复制，实现图文混排整段粘贴。
/// </summary>
public static class RichTextConverter
{
    // ================= XamlPackage 序列化 =================

    /// <summary>序列化为 base64(XamlPackage)，图片随文档内嵌</summary>
    public static string Serialize(FlowDocument doc)
    {
        using var ms = new MemoryStream();
        new TextRange(doc.ContentStart, doc.ContentEnd).Save(ms, DataFormats.XamlPackage);
        return Convert.ToBase64String(ms.ToArray());
    }

    public static FlowDocument? Deserialize(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        try
        {
            var doc = new FlowDocument { FontFamily = new FontFamily("Microsoft YaHei UI") };
            using var ms = new MemoryStream(Convert.FromBase64String(base64));
            new TextRange(doc.ContentStart, doc.ContentEnd).Load(ms, DataFormats.XamlPackage);
            return doc;
        }
        catch { return null; }
    }

    // ================= 类型判定：是不是「真的带格式」 =================

    /// <summary>
    /// 卡片存的是 XamlPackage（zip 包），纯文字卡也会被存成富文本包，所以不能拿「有没有 RichXaml」当富文本判据。
    /// 这里直接扫包里的 Document.xaml，看有没有加粗/斜体/下划线/删除线/链接/列表/图片/表格/底色这些真格式，
    /// 不构建 FlowDocument，批量列表里也不会卡。
    /// </summary>
    public static bool HasFormatting(string? base64) => Inspect(base64).Formatted;

    /// <summary>诊断用：返回包内条目名与 Document.xaml 原文（没有则空串）</summary>
    public static (bool Formatted, string Xaml, string Entries) Inspect(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return (false, "", "");
        try
        {
            using var ms = new MemoryStream(Convert.FromBase64String(base64));
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entries = string.Join(" | ", zip.Entries.Select(e => e.FullName));
            var doc = zip.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("Document.xaml", StringComparison.OrdinalIgnoreCase));
            if (doc == null) return (false, "", entries);
            using var reader = new StreamReader(doc.Open(), Encoding.UTF8);
            var xaml = reader.ReadToEnd();
            return (DetectMarkers(xaml), xaml, entries);
        }
        catch { return (false, "", ""); }
    }

    private static bool DetectMarkers(string xaml)
    {
        if (xaml.Length == 0) return false;
        if (xaml.Contains("<Hyperlink", StringComparison.Ordinal)) return true;      // 超链接
        if (xaml.Contains("<List", StringComparison.Ordinal)) return true;           // 有序/无序列表
        if (xaml.Contains("<Table", StringComparison.Ordinal)) return true;          // 表格
        if (xaml.Contains("<Image", StringComparison.Ordinal)) return true;          // 图片
        if (xaml.Contains("InlineUIContainer", StringComparison.Ordinal)) return true;
        if (Regex.IsMatch(xaml, "FontWeight=\"(Bold|SemiBold|DemiBold|ExtraBold|Black|ExtraBlack|Heavy)\""))
            return true;
        if (Regex.IsMatch(xaml, "FontStyle=\"(Italic|Oblique)\"")) return true;
        if (Regex.IsMatch(xaml, "TextDecorations=\"[^\"]*(Underline|Strikethrough)")) return true;
        if (Regex.IsMatch(xaml, "Background=\"#")) return true;                      // 文字底色
        return false;
    }

    public static string ToPlainText(FlowDocument doc)
        => new TextRange(doc.ContentStart, doc.ContentEnd).Text.Trim();

    /// <summary>统一普通中文内容字体；代码块及其子节点继续保留 Consolas。</summary>
    public static bool NormalizeFontFamily(FlowDocument doc)
    {
        var preferred = new FontFamily("Microsoft YaHei UI");
        var changed = false;
        if (!IsPreferred(doc.FontFamily))
        {
            doc.FontFamily = preferred;
            changed = true;
        }
        return NormalizeBlocks(doc.Blocks, preferred, false) || changed;
    }

    private static bool NormalizeBlocks(IEnumerable<Block> blocks, FontFamily preferred, bool inheritedCode)
    {
        var changed = false;
        foreach (var block in blocks)
        {
            var isCode = inheritedCode || IsCode(block.FontFamily);
            if (!isCode && !IsPreferred(block.FontFamily))
            {
                block.FontFamily = preferred;
                changed = true;
            }
            switch (block)
            {
                case Paragraph p:
                    if (NormalizeInlines(p.Inlines, preferred, isCode)) changed = true;
                    break;
                case Section section:
                    if (NormalizeBlocks(section.Blocks, preferred, isCode)) changed = true;
                    break;
                case List list:
                    foreach (var item in list.ListItems)
                    {
                        var itemCode = isCode || IsCode(item.FontFamily);
                        if (!itemCode && !IsPreferred(item.FontFamily))
                        {
                            item.FontFamily = preferred;
                            changed = true;
                        }
                        if (NormalizeBlocks(item.Blocks, preferred, itemCode)) changed = true;
                    }
                    break;
                case Table table:
                    foreach (var group in table.RowGroups)
                    foreach (var row in group.Rows)
                    foreach (var cell in row.Cells)
                    {
                        var cellCode = isCode || IsCode(cell.FontFamily);
                        if (!cellCode && !IsPreferred(cell.FontFamily))
                        {
                            cell.FontFamily = preferred;
                            changed = true;
                        }
                        if (NormalizeBlocks(cell.Blocks, preferred, cellCode)) changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    private static bool NormalizeInlines(IEnumerable<Inline> inlines, FontFamily preferred, bool inheritedCode)
    {
        var changed = false;
        foreach (var inline in inlines)
        {
            var isCode = inheritedCode || IsCode(inline.FontFamily);
            if (!isCode && !IsPreferred(inline.FontFamily))
            {
                inline.FontFamily = preferred;
                changed = true;
            }
            switch (inline)
            {
                case Span span:
                    if (NormalizeInlines(span.Inlines, preferred, isCode)) changed = true;
                    break;
                case AnchoredBlock anchored:
                    if (NormalizeBlocks(anchored.Blocks, preferred, isCode)) changed = true;
                    break;
            }
        }
        return changed;
    }

    private static bool IsPreferred(FontFamily? family)
        => string.Equals(family?.Source?.Trim(), "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase);

    private static bool IsCode(FontFamily? family)
        => family?.Source?.Contains("Consolas", StringComparison.OrdinalIgnoreCase) == true;

    // ================= RTF 转换 =================

    public static string ToRtf(FlowDocument doc)
    {
        var w = new RtfWriter();
        w.Raw(@"{\rtf1\ansi\ansicpg936\deff0{\fonttbl{\f0\fnil\fcharset134 Microsoft YaHei UI;}{\f1\fnil Consolas;}}");
        w.Raw("\n");
        WalkBlocks(doc.Blocks, w);
        w.Raw("\n}");
        return w.Finish();
    }

    private static void WalkBlocks(BlockCollection blocks, RtfWriter w)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    w.Raw(@"{\pard\sa100\sl240\slmult1\f0\fs22 ");
                    WriteInlines(p.Inlines, w);
                    w.Raw(@"\par}");
                    w.Raw("\n");
                    break;

                case BlockUIContainer buc when buc.Child is Image blockImg:
                    // 独占段落的块级图片，按独立段落输出 \pict
                    w.Raw(@"{\pard\sa100\sl240\slmult1\f0\fs22 ");
                    WriteImage(blockImg, w);
                    w.Raw(@"\par}");
                    w.Raw("\n");
                    break;

                case List list:
                    var index = 1;
                    foreach (var item in list.ListItems)
                    {
                        foreach (var b in item.Blocks)
                        {
                            w.Raw(@"{\pard\sa100\sl240\slmult1\f0\fs22 ");
                            var marker = list.MarkerStyle switch
                            {
                                TextMarkerStyle.Decimal => $"{index}. ",
                                TextMarkerStyle.Disc => "• ",
                                TextMarkerStyle.Circle => "○ ",
                                TextMarkerStyle.Square => "▪ ",
                                _ => ""
                            };
                            w.Text(marker);
                            if (b is Paragraph lp) WriteInlines(lp.Inlines, w);
                            else WalkBlocks(new[] { b }, w);
                            w.Raw(@"\par}");
                            w.Raw("\n");
                        }
                        index++;
                    }
                    break;

                case Section s:
                    WalkBlocks(s.Blocks, w);
                    break;

                case Table table:
                    // 表格降级为按行文本
                    foreach (var rg in table.RowGroups)
                        foreach (var row in rg.Rows)
                        {
                            w.Raw(@"{\pard\sa100\sl240\slmult1\f0\fs22 ");
                            foreach (var cell in row.Cells)
                                WalkBlocks(cell.Blocks, w);
                            w.Raw(@"\par}");
                            w.Raw("\n");
                        }
                    break;
            }
        }
    }

    private static void WalkBlocks(IEnumerable<Block> blocks, RtfWriter w)
    {
        foreach (var b in blocks)
            if (b is Paragraph p) WriteInlines(p.Inlines, w);
    }

    private static void WriteInlines(InlineCollection inlines, RtfWriter w)
    {
        foreach (var inl in inlines)
        {
            switch (inl)
            {
                case Run run:
                    WriteRun(run, w);
                    break;

                case Hyperlink link:
                    var url = link.NavigateUri?.ToString() ?? "";
                    w.Raw(@"{\field{\*\fldinst HYPERLINK """ + EscapeField(url) + @"""}{\fldrslt ");
                    WriteInlines(link.Inlines, w);
                    w.Raw("}}");
                    break;

                case InlineUIContainer container when container.Child is Image img:
                    WriteImage(img, w);
                    break;

                case LineBreak:
                    w.Raw(@"\line ");
                    break;

                case Bold bold:
                    w.Raw(@"\b ");
                    WriteInlines(bold.Inlines, w);
                    w.Raw(@"\b0 ");
                    break;

                case Italic italic:
                    w.Raw(@"\i ");
                    WriteInlines(italic.Inlines, w);
                    w.Raw(@"\i0 ");
                    break;

                case Underline underline:
                    w.Raw(@"\ul ");
                    WriteInlines(underline.Inlines, w);
                    w.Raw(@"\ul0 ");
                    break;

                case Span span:
                    WriteInlines(span.Inlines, w);
                    break;
            }
        }
    }

    private static void WriteRun(Run run, RtfWriter w)
    {
        var bold = run.FontWeight == FontWeights.Bold;
        var italic = run.FontStyle == FontStyles.Italic;
        var underline = run.TextDecorations.Any(d => d.Location == TextDecorationLocation.Underline);
        var colorIdx = run.Foreground is SolidColorBrush scb ? w.ColorIndex(scb.Color) : 0;
        var bgIdx = run.Background is SolidColorBrush bg ? w.ColorIndex(bg.Color) : 0;
        var isCode = run.FontFamily?.Source?.Contains("Consolas") == true;
        var fs = run.FontSize > 0 ? (int)Math.Round(run.FontSize * 2) : 22;

        if (bold) w.Raw(@"\b ");
        if (italic) w.Raw(@"\i ");
        if (underline) w.Raw(@"\ul ");
        if (colorIdx > 0) w.Raw($@"\cf{colorIdx} ");
        if (bgIdx > 0) w.Raw($@"\highlight{bgIdx} ");
        if (isCode) w.Raw(@"\f1 ");
        w.Raw($@"\fs{fs} ");
        w.Text(run.Text);
        if (isCode) w.Raw(@"\f0 ");
        if (bgIdx > 0) w.Raw(@"\highlight0 ");
        if (colorIdx > 0) w.Raw(@"\cf0 ");
        w.Raw(@"\fs22 ");
        if (underline) w.Raw(@"\ul0 ");
        if (italic) w.Raw(@"\i0 ");
        if (bold) w.Raw(@"\b0 ");
    }

    /// <summary>内联图片 → \pict\pngblip，宽高压到 800px 以内避免 RTF 过大</summary>
    private static void WriteImage(Image img, RtfWriter w)
    {
        if (img.Source is not BitmapSource bmp) return;

        try
        {
            var scale = 1.0;
            if (bmp.PixelWidth > 800) scale = 800.0 / bmp.PixelWidth;
            BitmapSource outBmp = bmp;
            if (scale < 1.0)
                outBmp = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(outBmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var bytes = ms.ToArray();

            // 显示尺寸：优先用编辑器里设的宽高（DIP=pt），否则按像素
            var wPt = double.IsNaN(img.Width) || img.Width <= 0 ? outBmp.PixelWidth * 72.0 / 96.0 : img.Width;
            var hPt = double.IsNaN(img.Height) || img.Height <= 0 ? outBmp.PixelHeight * 72.0 / 96.0 : img.Height;
            var wTw = (int)Math.Round(wPt * 20);
            var hTw = (int)Math.Round(hPt * 20);

            w.Raw($"{{\\pict\\pngblip\\picw{outBmp.PixelWidth}\\pich{outBmp.PixelHeight}\\picwgoal{wTw}\\pichgoal{hTw} ");
            w.Raw(Convert.ToHexString(bytes).ToLowerInvariant());
            w.Raw("}");
        }
        catch
        {
            w.Text("[图片]");
        }
    }

    private static string EscapeField(string s)
        => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("{", "\\{").Replace("}", "\\}");

    /// <summary>RTF 写出器：文本转义、颜色表管理</summary>
    private sealed class RtfWriter
    {
        private readonly StringBuilder _sb = new();
        private readonly List<Color> _colors = new();

        public void Raw(string s) => _sb.Append(s);

        public int ColorIndex(Color c)
        {
            for (var i = 0; i < _colors.Count; i++)
                if (_colors[i].Equals(c)) return i + 1;
            _colors.Add(c);
            return _colors.Count;
        }

        /// <summary>文本写入：ASCII 直出，其余按 \uN?（signed 16 位）转义</summary>
        public void Text(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var sb = new StringBuilder();
            foreach (var ch in text)
            {
                switch (ch)
                {
                    case '\\': sb.Append(@"\\"); break;
                    case '{': sb.Append(@"\{"); break;
                    case '}': sb.Append(@"\}"); break;
                    case '\r': break;
                    case '\n': sb.Append(@"\line "); break;
                    default:
                        if (ch < 128) sb.Append(ch);
                        else sb.Append("\\u").Append(((short)ch).ToString(CultureInfo.InvariantCulture)).Append('?');
                        break;
                }
            }
            _sb.Append(sb);
        }

        /// <summary>收尾：颜色表插到头部字体表之后</summary>
        public string Finish()
        {
            if (_colors.Count > 0)
            {
                var tbl = new StringBuilder(@"{\colortbl ;");
                foreach (var c in _colors)
                    tbl.Append(@"\red").Append(c.R).Append(@"\green").Append(c.G).Append(@"\blue").Append(c.B).Append(';');
                tbl.Append('}');
                // 字体表结束（";\f0 ... ;}}" 的两个右括号）之后插入颜色表
                var rtf = _sb.ToString();
                var fontEnd = rtf.IndexOf("}}", StringComparison.Ordinal);
                return rtf.Insert(fontEnd + 2, tbl.ToString());
            }
            return _sb.ToString();
        }
    }
}
