using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatSnippet;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;

namespace ChatSnippet.Views;

/// <summary>
/// blocks（text / hyperlink / img）→ FlowDocument。
/// 飞书同步回读时，段落里的字体格式被编码成 Markdown 记号写进文字（**粗体**、*斜体*、__下划线__、~~删除线~~、`代码`、[文字](链接)），
/// 行首还有 `• ` / `- ` / `1. ` 这样的列表记号。这里把它们还原成真正的字体格式和列表，
/// 打开块卡编辑器或阅读模式时就不会再看到裸露的星号。
/// </summary>
internal static class MarkdownDoc
{
    /// <summary>图片宽度上限，&lt;=0 表示不定宽（由外层按窗口宽度收窄）</summary>
    public static FlowDocument Build(IEnumerable<ContentBlock>? blocks, double imageWidth = 480)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        List? list = null;

        void CloseList()
        {
            if (list == null) return;
            doc.Blocks.Add(list);
            list = null;
        }

        foreach (var b in blocks ?? Array.Empty<ContentBlock>())
        {
            switch ((b.Type ?? "text").ToLowerInvariant())
            {
                case "img":
                {
                    CloseList();
                    var img = LoadImage(b.Src, imageWidth);
                    if (img != null) doc.Blocks.Add(new Paragraph(new InlineUIContainer(img)));
                    break;
                }
                case "hyperlink":
                {
                    CloseList();
                    var p = new Paragraph();
                    p.Inlines.Add(MakeLink(string.IsNullOrWhiteSpace(b.Text) ? b.Url : b.Text, b.Url));
                    doc.Blocks.Add(p);
                    break;
                }
                default:
                {
                    var raw = (b.Content ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                    foreach (var line in raw.Split('\n'))
                    {
                        var text = line.Replace("\t", "    ");
                        var marker = TakeMarker(ref text);
                        if (text.Trim().Length == 0) { CloseList(); continue; }
                        if (marker == ListMarker.None)
                        {
                            CloseList();
                            doc.Blocks.Add(ParagraphOf(text));
                        }
                        else
                        {
                            if (list == null || (ListMarker)list.Tag != marker)
                            {
                                CloseList();
                                list = new List
                                {
                                    MarkerStyle = marker == ListMarker.Decimal ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                                    Margin = new Thickness(20, 0, 0, 0),
                                    Padding = new Thickness(0),
                                    Tag = marker,
                                };
                            }
                            list.ListItems.Add(new ListItem(ParagraphOf(text)));
                        }
                    }
                    break;
                }
            }
        }
        CloseList();
        return doc;
    }

    private enum ListMarker { None, Disc, Decimal }

    private static ListMarker TakeMarker(ref string text)
    {
        var t = text.TrimStart();
        if (t.StartsWith("• ", StringComparison.Ordinal)) { text = t.Substring(2); return ListMarker.Disc; }
        if (t.StartsWith("- ", StringComparison.Ordinal)) { text = t.Substring(2); return ListMarker.Disc; }
        if (t.StartsWith("· ", StringComparison.Ordinal)) { text = t.Substring(2); return ListMarker.Disc; }
        var digits = 0;
        while (digits < t.Length && char.IsDigit(t[digits])) digits++;
        if (digits > 0 && digits <= 3 && digits + 1 < t.Length)
        {
            var sep = t[digits];
            if ((sep == '.' || sep == ')') && t[digits + 1] == ' ')
            {
                text = t.Substring(digits + 2);
                return ListMarker.Decimal;
            }
        }
        return ListMarker.None;
    }

    private static Paragraph ParagraphOf(string text)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
        AppendInlines(text, p.Inlines);
        return p;
    }

    private static void AppendInlines(string text, InlineCollection target)
    {
        var sb = new StringBuilder();
        var i = 0;

        void Flush()
        {
            if (sb.Length == 0) return;
            target.Add(new Run(sb.ToString()));
            sb.Clear();
        }

        while (i < text.Length)
        {
            var ch = text[i];

            if (ch == '`' && TryWrap(text, i, "`", out var code, out var afterCode))
            {
                Flush();
                target.Add(new Run(code) { FontFamily = new FontFamily("Consolas, Microsoft YaHei UI") });
                i = afterCode;
                continue;
            }
            if (ch == '[' && TryLink(text, i, out var linkText, out var url, out var afterLink))
            {
                Flush();
                target.Add(MakeLink(linkText, url));
                i = afterLink;
                continue;
            }
            if (ch == '*' && TryWrap(text, i, "**", out var bold, out var afterBold))
            {
                Flush();
                var b = new Bold();
                AppendInlines(bold, b.Inlines);
                target.Add(b);
                i = afterBold;
                continue;
            }
            if (ch == '_' && TryWrap(text, i, "__", out var under, out var afterUnder))
            {
                Flush();
                var u = new Underline();
                AppendInlines(under, u.Inlines);
                target.Add(u);
                i = afterUnder;
                continue;
            }
            if (ch == '~' && TryWrap(text, i, "~~", out var strike, out var afterStrike))
            {
                Flush();
                var s = new Span { TextDecorations = TextDecorations.Strikethrough };
                AppendInlines(strike, s.Inlines);
                target.Add(s);
                i = afterStrike;
                continue;
            }
            if (ch == '*' && TryWrap(text, i, "*", out var italic, out var afterItalic))
            {
                Flush();
                var it = new Italic();
                AppendInlines(italic, it.Inlines);
                target.Add(it);
                i = afterItalic;
                continue;
            }
            sb.Append(ch);
            i++;
        }
        Flush();
    }

    private static bool TryWrap(string text, int start, string mark, out string inner, out int next)
    {
        inner = "";
        next = start;
        if (start + mark.Length * 2 > text.Length) return false;
        if (!text.AsSpan(start).StartsWith(mark)) return false;
        var bodyStart = start + mark.Length;
        if (bodyStart >= text.Length) return false;
        if (mark.Length == 1 && text[bodyStart] == '*') return false; // 交给 ** 分支
        var close = text.IndexOf(mark, bodyStart, StringComparison.Ordinal);
        if (close <= bodyStart) return false;
        inner = text.Substring(bodyStart, close - bodyStart);
        if (inner.Trim().Length == 0 || inner.Contains('\n')) return false;
        next = close + mark.Length;
        return true;
    }

    private static bool TryLink(string text, int start, out string label, out string url, out int next)
    {
        label = "";
        url = "";
        next = start;
        if (text[start] != '[') return false;
        var closeBracket = text.IndexOf(']', start + 1);
        if (closeBracket < 0) return false;
        if (closeBracket + 1 >= text.Length || text[closeBracket + 1] != '(') return false;
        var closeParen = text.IndexOf(')', closeBracket + 2);
        if (closeParen < 0) return false;
        url = text.Substring(closeBracket + 2, closeParen - closeBracket - 2).Trim();
        label = text.Substring(start + 1, closeBracket - start - 1);
        if (url.Length == 0) return false;
        next = closeParen + 1;
        return true;
    }

    private static Hyperlink MakeLink(string? label, string? url)
    {
        var link = new Hyperlink(new Run(string.IsNullOrEmpty(label) ? (url ?? "") : label));
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            link.NavigateUri = uri;
            link.ToolTip = url;
            link.RequestNavigate += (_, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                    e.Handled = true;
                }
                catch { /* 打不开就算了 */ }
            };
        }
        return link;
    }

    private static Image? LoadImage(string? path, double width)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly
            };
            if (width > 0) img.Width = Math.Min(width, bmp.Width);
            return img;
        }
        catch (Exception ex)
        {
            App.Log("块卡图片加载失败: " + ex.Message);
            return null;
        }
    }
}
