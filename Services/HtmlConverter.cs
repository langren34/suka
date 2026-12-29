using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;

namespace ChatSnippet.Services;

/// <summary>
/// FlowDocument → HTML，图片落盘为本地缓存 PNG、以 file:// 引用（与 Word 复制图片一致），
/// 包装为 CF_HTML 剪贴板格式。飞书等编辑器会过滤 data: 内嵌图，本地路径可被识别并上传。
/// </summary>
public static class HtmlConverter
{
    public static string ToHtmlFragment(FlowDocument doc)
    {
        var sb = new StringBuilder();
        WalkBlocks(doc.Blocks, sb);
        return sb.ToString();
    }

    /// <summary>CF_HTML 标准包装（Version/StartHTML/EndHTML/StartFragment/EndFragment 偏移）</summary>
    public static string ToCfHtml(FlowDocument doc)
    {
        var fragment = ToHtmlFragment(doc);
        const string prefix = "Version:0.9\r\nStartHTML:00000000\r\nEndHTML:00000000\r\nStartFragment:00000000\r\nEndFragment:00000000\r\n";
        const string pre = "<html><body><!--StartFragment-->";
        const string post = "<!--EndFragment--></body></html>";

        var enc = Encoding.UTF8;
        var startHtml = enc.GetByteCount(prefix);
        var startFrag = startHtml + enc.GetByteCount(pre);
        var endFrag = startFrag + enc.GetByteCount(fragment);
        var endHtml = endFrag + enc.GetByteCount(post);

        var header = prefix
            .Replace("StartHTML:00000000", $"StartHTML:{startHtml:D8}")
            .Replace("EndHTML:00000000", $"EndHTML:{endHtml:D8}")
            .Replace("StartFragment:00000000", $"StartFragment:{startFrag:D8}")
            .Replace("EndFragment:00000000", $"EndFragment:{endFrag:D8}");
        return header + pre + fragment + post;
    }

    private static void WalkBlocks(BlockCollection blocks, StringBuilder sb)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    var isCode = p.FontFamily?.Source?.Contains("Consolas") == true
                                 || p.Inlines.OfType<Run>().Any(r => r.FontFamily?.Source?.Contains("Consolas") == true);
                    sb.Append(isCode
                        ? "<pre style=\"font-family:Consolas,monospace;background:#F2F3F5;padding:8px 10px;border-radius:6px;margin:4px 0;\">"
                        : "<p style=\"margin:4px 0;\">");
                    WriteInlines(p.Inlines, sb);
                    sb.Append(isCode ? "</pre>" : "</p>");
                    break;

                case BlockUIContainer buc when buc.Child is Image blockImg:
                    // 独占段落的块级图片（编辑器在空段插图时会产生这种结构）
                    sb.Append("<p style=\"margin:4px 0;\">");
                    WriteImage(blockImg, sb);
                    sb.Append("</p>");
                    break;

                case List list:
                    var ordered = list.MarkerStyle == TextMarkerStyle.Decimal;
                    sb.Append(ordered ? "<ol style=\"margin:4px 0;padding-left:22px;\">"
                                      : "<ul style=\"margin:4px 0;padding-left:22px;\">");
                    foreach (var item in list.ListItems)
                    {
                        sb.Append("<li>");
                        foreach (var b in item.Blocks)
                            if (b is Paragraph lp) WriteInlines(lp.Inlines, sb);
                        sb.Append("</li>");
                    }
                    sb.Append(ordered ? "</ol>" : "</ul>");
                    break;

                case Section s:
                    WalkBlocks(s.Blocks, sb);
                    break;
            }
        }
    }

    private static void WriteInlines(InlineCollection inlines, StringBuilder sb)
    {
        foreach (var inl in inlines)
        {
            switch (inl)
            {
                case Run run:
                    WriteRun(run, sb);
                    break;

                case Hyperlink link:
                    var url = link.NavigateUri?.ToString() ?? "";
                    sb.Append("<a href=\"").Append(Escape(url)).Append("\">");
                    WriteInlines(link.Inlines, sb);
                    sb.Append("</a>");
                    break;

                case InlineUIContainer container when container.Child is Image img:
                    WriteImage(img, sb);
                    break;

                case LineBreak:
                    sb.Append("<br/>");
                    break;

                case Bold bold:
                    sb.Append("<b>");
                    WriteInlines(bold.Inlines, sb);
                    sb.Append("</b>");
                    break;

                case Italic italic:
                    sb.Append("<i>");
                    WriteInlines(italic.Inlines, sb);
                    sb.Append("</i>");
                    break;

                case Underline underline:
                    sb.Append("<u>");
                    WriteInlines(underline.Inlines, sb);
                    sb.Append("</u>");
                    break;

                case Span span:
                    WriteInlines(span.Inlines, sb);
                    break;
            }
        }
    }

    private static void WriteRun(Run run, StringBuilder sb)
    {
        var isCode = run.FontFamily?.Source?.Contains("Consolas") == true;
        var bold = run.FontWeight == FontWeights.Bold;
        var italic = run.FontStyle == FontStyles.Italic;

        if (isCode) sb.Append("<code style=\"font-family:Consolas,monospace;background:#F2F3F5;padding:1px 4px;border-radius:4px;\">");
        if (bold) sb.Append("<b>");
        if (italic) sb.Append("<i>");
        sb.Append(Escape(run.Text).Replace("\r\n", "<br/>").Replace("\n", "<br/>"));
        if (italic) sb.Append("</i>");
        if (bold) sb.Append("</b>");
        if (isCode) sb.Append("</code>");
    }

    private static void WriteImage(Image img, StringBuilder sb)
    {
        if (img.Source is not BitmapSource bmp) return;
        try
        {
            var scale = 1.0;
            if (bmp.PixelWidth > 800) scale = 800.0 / bmp.PixelWidth;
            BitmapSource outBmp = bmp;
            if (scale < 1.0) outBmp = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(outBmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var uri = CacheImagePng(ms.ToArray());

            var w = double.IsNaN(img.Width) || img.Width <= 0 ? outBmp.PixelWidth : (int)img.Width;
            sb.Append("<img src=\"").Append(uri)
              .Append("\" width=\"").Append(w).Append("\" style=\"max-width:100%;vertical-align:middle;\"/>");
        }
        catch
        {
            sb.Append("[图片]");
        }
    }

    /// <summary>图片写入本地缓存目录，按内容哈希去重，返回 file:/// URI</summary>
    private static string CacheImagePng(byte[] pngBytes)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ChatSnippet", "paste_cache");
        Directory.CreateDirectory(dir);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(pngBytes))[..20];
        var path = Path.Combine(dir, hash + ".png");
        if (!File.Exists(path)) File.WriteAllBytes(path, pngBytes);
        return new Uri(path).AbsoluteUri;
    }

    private static string Escape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }
}
