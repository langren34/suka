using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatSnippet.Services;
using Image = System.Windows.Controls.Image;
using Size = System.Windows.Size;

namespace ChatSnippet.Views;

/// <summary>
/// 卡片 → 预览长图：RichXaml 离屏渲染为位图（192dpi 两倍超采，Freeze 后可共享），
/// 按 卡片Id+更新时间 缓存。避免 FlowDocument 单主限制与反复解析。
/// </summary>
public sealed class CardDocConverter : IValueConverter
{
    private const double PreviewWidth = 258;

    /// <summary>单张预览图最高 1600 DIP（2 倍超采即 3200px），超高卡片只保留前段，避免一张图几十 MB</summary>
    private const double MaxHeight = 1600;

    /// <summary>预览图缓存上限：超过后按最早写入的顺序淘汰，防止几百张卡把内存吃满拖慢输入</summary>
    private const int CacheLimit = 120;

    private static readonly Dictionary<long, (DateTime stamp, ImageSource img)> Cache = new();
    private static readonly Queue<long> CacheOrder = new();

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Card c) return null;
        // 富文本卡按 RichXaml 渲染；普通块卡只有带图片时才渲染，不然纯文字卡片没必要耗这一笔
        if (string.IsNullOrWhiteSpace(c.RichXaml) && !c.Blocks.Any(b => b.Type == "img")) return null;
        if (Cache.TryGetValue(c.Id, out var entry) && entry.stamp == c.UpdatedAt) return entry.img;
        try
        {
            var img = Render(c);
            if (img != null)
            {
                Cache[c.Id] = (c.UpdatedAt, img);
                CacheOrder.Enqueue(c.Id);
                while (CacheOrder.Count > CacheLimit)
                {
                    var old = CacheOrder.Dequeue();
                    if (CacheOrder.Contains(old)) continue;
                    Cache.Remove(old);
                }
            }
            return img;
        }
        catch (Exception ex)
        {
            App.Log("预览渲染失败: " + ex.Message);
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    internal static ImageSource? Render(Card c)
    {
        var doc = RichTextConverter.Deserialize(c.RichXaml);
        if (doc == null)
        {
            // 块卡：按 blocks 还原（格式记号、列表、图片），比纯文本摘要更像卡片本身
            if (!c.Blocks.Any(b => b.Type == "img")) return null;
            doc = MarkdownDoc.Build(c.Blocks, 0);
        }
        RichTextConverter.NormalizeFontFamily(doc);
        doc.PageWidth = PreviewWidth;
        doc.PagePadding = new Thickness(0);
        doc.FontSize = 12;
        doc.LineHeight = 20;
        NormalizeImages(doc.Blocks);

        var viewer = new FlowDocumentScrollViewer
        {
            Document = doc,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        viewer.Measure(new Size(PreviewWidth, MaxHeight));
        var h = Math.Max(20, Math.Min(viewer.DesiredSize.Height, MaxHeight));
        viewer.Arrange(new Rect(0, 0, PreviewWidth, h));
        viewer.UpdateLayout();

        const double scale = 2; // 192dpi，高分屏清晰
        var bmp = new RenderTargetBitmap(
            (int)(PreviewWidth * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(viewer);
        bmp.Freeze();
        return bmp;
    }

    private static void NormalizeImages(BlockCollection blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case BlockUIContainer buc when buc.Child is Image img:
                    LimitImage(img);
                    break;
                case Paragraph p:
                    NormalizeInlines(p.Inlines);
                    break;
                case List list:
                    foreach (var item in list.ListItems) NormalizeImages(item.Blocks);
                    break;
                case Section s:
                    NormalizeImages(s.Blocks);
                    break;
            }
        }
    }

    private static void NormalizeInlines(InlineCollection inlines)
    {
        foreach (var inl in inlines)
        {
            switch (inl)
            {
                case InlineUIContainer { Child: Image img }:
                    LimitImage(img);
                    break;
                case Span span:
                    NormalizeInlines(span.Inlines);
                    break;
            }
        }
    }

    private static void LimitImage(Image img)
    {
        if (double.IsNaN(img.Width) || img.Width <= 0) return;
        if (img.Width <= PreviewWidth) return;
        var ratio = PreviewWidth / img.Width;
        if (!double.IsNaN(img.Height) && img.Height > 0) img.Height *= ratio;
        img.Width = PreviewWidth;
    }
}
