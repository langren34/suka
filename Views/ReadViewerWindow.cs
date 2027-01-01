using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ChatSnippet.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;

namespace ChatSnippet.Views;

/// <summary>
/// 阅读模式阅览框（v1.2.13）：只读展示整张卡片 / 一条剪贴板记录的完整内容。
/// 阅读模式下双击不再直接复制，双击改为打开这个窗口；底部仍保留复制、粘贴、编辑。
/// 正文用 FlowDocumentScrollViewer（天然只读、可选中文字）或只读 TextBox，图片按窗口宽度缩放。
/// </summary>
public static class ReadViewerWindow
{
    private const string FontName = "Microsoft YaHei UI";
    private sealed record NaturalSize(double Width, double Height);
    private static readonly ConditionalWeakTable<Image, NaturalSize> OriginalImageSizes = new();

    /// <summary>最近一次打开的阅览框（自测/截图用）</summary>
    internal static Window? LastShown { get; private set; }

    /// <summary>阅览框里的「复制」按钮（自测用）</summary>
    internal static Button? DemoCopyButton { get; private set; }

    /// <summary>卡片阅览框</summary>
    public static Window ShowCard(Window owner, Card card,
        Func<Task<bool>> copy, Action<Window>? paste, Action<Window> edit)
    {
        var title = string.IsNullOrWhiteSpace(card.Title) ? "未命名卡片" : card.Title;
        var meta = new List<string> { "更新于 " + card.ExactTime };
        var path = card.CategoryPath;
        if (!string.IsNullOrWhiteSpace(path)) meta.Add(path);
        if (card.Favorite) meta.Add("★ 已收藏");

        var head = Header(card.TypeLabel, card.TypeChipBg, card.TypeChipFg,
            string.Join(" · ", meta), title, cyan: false);
        var body = CardBody(card);
        var win = Build(owner, head, body, "只读预览 · 双击不再直接复制，需要内容请点下方「复制」", closeText: "关闭",
            pasteEnabled: card.IsRich,
            pasteTip: "自动粘贴到刚才的聊天窗口（飞书/微信图文逐段粘贴）",
            onCopy: copy,
            onPaste: paste,
            onEdit: edit);
        win.Show();
        win.Activate();
        return win;
    }

    /// <summary>剪贴板记录阅览框（图像 / 文本 / 富文本都支持）</summary>
    public static Window ShowClip(Window owner, ClipItem item,
        Func<Task<bool>> copy, Action<Window> paste)
    {
        var meta = new List<string> { item.RelativeTime };
        if (!string.IsNullOrWhiteSpace(item.Source)) meta.Add(item.Source);
        meta.Add(item.Kind == "image" ? item.SizeText : $"{item.Text.Length} 字");
        if (item.Pinned) meta.Add("置顶");

        var title = item.Kind == "image" ? $"图片 {item.Width}×{item.Height}" : item.Summary;
        var head = Header(item.KindLabel, item.KindBand, item.KindBandInk,
            string.Join(" · ", meta), title, cyan: true);
        var body = ClipBody(item);
        var win = Build(owner, head, body, "剪切板记录 · 只读查看，复制请点下方「复制」", closeText: "关闭",
            pasteEnabled: true,
            pasteTip: "直接粘贴到刚才的聊天窗口",
            onCopy: copy,
            onPaste: paste,
            onEdit: null);
        win.Show();
        win.Activate();
        return win;
    }

    // ---------- 正文 ----------

    private static FrameworkElement CardBody(Card card)
    {
        var doc = RichTextConverter.Deserialize(card.RichXaml);
        if (doc != null)
        {
            // 保留编辑器里的字号、字体和段内格式；旧版同步写入的固定行高会挤压行内图片，阅读时恢复自动行高。
            doc.PagePadding = new Thickness(0);
            doc.LineHeight = double.NaN;
            return DocView(doc);
        }
        // 块卡：按 blocks 顺序还原成带格式的文档（字体记号、列表、图片都在原位），比纯文本更贴近卡片内容
        if (card.Blocks is { Count: > 0 })
        {
            var blockDoc = MarkdownDoc.Build(card.Blocks, 0);
            blockDoc.PagePadding = new Thickness(0);
            blockDoc.FontSize = 13.5;
            blockDoc.LineHeight = double.NaN;
            return DocView(blockDoc);
        }
        return PlainBody(card.PlainText);
    }

    private static FrameworkElement ClipBody(ClipItem item)
    {
        if (item.Kind == "image") return ImageBody(item);
        if (item.Kind == "rich")
        {
            var payload = ClipStore.ReadRich(item);
            if (payload != null)
            {
                var doc = RtfToDocument(payload.Rtf);
                if (doc != null) return DocView(doc);
                if (!string.IsNullOrWhiteSpace(payload.Plain)) return PlainBody(payload.Plain);
            }
        }
        return PlainBody(item.Text);
    }

    private static readonly string[] RtfFormats = { DataFormats.Rtf };

    /// <summary>剪贴板里的 RTF 还原成 FlowDocument；失败返回 null，由调用方退回纯文本</summary>
    private static FlowDocument? RtfToDocument(string? rtf)
    {
        if (string.IsNullOrWhiteSpace(rtf)) return null;
        try
        {
            var doc = new FlowDocument { PagePadding = new Thickness(0) };
            var range = new TextRange(doc.ContentStart, doc.ContentEnd);
            var bytes = Encoding.Latin1.GetBytes(rtf.TrimEnd('\0'));
            using var ms = new MemoryStream(bytes);
            range.Load(ms, RtfFormats[0]);
            doc.PagePadding = new Thickness(0);
            doc.LineHeight = double.NaN;
            return doc;
        }
        catch (Exception ex)
        {
            App.Log("阅览框解析富文本失败: " + ex.Message);
            return null;
        }
    }

    private static FrameworkElement DocView(FlowDocument doc)
    {
        var viewer = new FlowDocumentScrollViewer
        {
            Document = doc,
            Padding = new Thickness(18, 14, 12, 12),
            BorderThickness = new Thickness(0),
            Background = Brushes.White,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            FontFamily = new FontFamily(FontName),
        };
        viewer.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(DocViewer_PreviewMouseLeftButtonDown), true);
        // 宽高一起按比例调整，不能只设 MaxWidth 而保留旧 Height，否则会留下异常占位和段间距。
        FitImagesToWidth(doc, 596);
        viewer.SizeChanged += (_, e) => FitImagesToWidth(doc, Math.Max(120, e.NewSize.Width - 64));
        return viewer;
    }

    private static void FitImagesToWidth(FlowDocument doc, double limit)
    {
        foreach (var img in DocumentImages(doc))
        {
            PrepareImageForPopup(img);
            var original = OriginalImageSizes.GetValue(img, key =>
            {
                var sourceWidth = key.Source?.Width ?? 0;
                var sourceHeight = key.Source?.Height ?? 0;
                var width = !double.IsNaN(key.Width) && key.Width > 0 ? key.Width : sourceWidth;
                var height = !double.IsNaN(key.Height) && key.Height > 0
                    ? key.Height
                    : width > 0 && sourceWidth > 0 ? width * sourceHeight / sourceWidth : sourceHeight;
                return new NaturalSize(width, height);
            });
            if (original.Width <= 0 || original.Height <= 0) continue;
            var (width, height) = FitImageSize(original.Width, original.Height, limit);
            if (width <= 0 || height <= 0) continue;
            img.Width = width;
            img.Height = height;
            img.Stretch = Stretch.Uniform;
            img.StretchDirection = StretchDirection.Both;
        }
    }

    private static void PrepareImageForPopup(Image img)
    {
        img.Cursor = Cursors.Hand;
        img.ToolTip = "双击打开大图";
    }

    private static void DocViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var img = FindImageFromEventSource(e.OriginalSource)
                  ?? FindImageFromEventSource(e.Source);
        if (img == null && sender is FlowDocumentScrollViewer viewer)
            img = FindImageAtMousePoint(viewer, e);
        if (img == null) return;
        Image_MouseLeftButtonDown(img, e);
    }

    private static Image? FindImageFromEventSource(object? source)
    {
        DependencyObject? current = source as DependencyObject;
        while (current != null)
        {
            if (current is Image image) return image;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static Image? FindImageAtMousePoint(FlowDocumentScrollViewer viewer, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(viewer);
        foreach (var img in DocumentImages(viewer.Document))
        {
            if (img.ActualWidth <= 0 || img.ActualHeight <= 0) continue;
            try
            {
                var bounds = img.TransformToVisual(viewer)
                    .TransformBounds(new Rect(0, 0, img.ActualWidth, img.ActualHeight));
                if (bounds.Contains(point)) return img;
            }
            catch (InvalidOperationException)
            {
                // 图片尚未完成布局时坐标变换不可用，跳过本次命中。
            }
        }
        return null;
    }

    private static void Image_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image img || e.ClickCount < 2) return;
        ImageViewerWindow.ShowFor(img);
        e.Handled = true;
    }

    private static (double Width, double Height) FitImageSize(double originalWidth, double originalHeight, double limit)
    {
        if (originalWidth <= 0 || originalHeight <= 0 || limit <= 0) return (0, 0);
        var width = Math.Min(originalWidth, limit);
        return (width, width * originalHeight / originalWidth);
    }

    internal static (double Width, double Height) FitImageSizeForTest(double originalWidth, double originalHeight, double limit)
        => FitImageSize(originalWidth, originalHeight, limit);

    /// <summary>发布产物自测：从最近一个阅读窗口找第一张图片，用真实双击打开大图。</summary>
    internal static async Task<string> DemoDoubleClickFirstImageAsync()
    {
        if (LastShown == null) return "FAIL 没有阅读窗口";
        Image? first = null;
        FlowDocumentScrollViewer? documentViewer = null;
        void Walk(DependencyObject node)
        {
            if (first != null) return;
            if (node is FlowDocumentScrollViewer viewer) documentViewer ??= viewer;
            if (node is Image img && img.Source != null)
            {
                first = img;
                return;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                Walk(VisualTreeHelper.GetChild(node, i));
                if (first != null) return;
            }
        }
        Walk(LastShown);
        // FlowDocument 的内容元素属于逻辑树，不一定出现在可视树里；回到真实 Document 查找。
        first ??= documentViewer == null ? null : DocumentImages(documentViewer.Document).FirstOrDefault();
        if (first == null) return "FAIL 阅读窗口没有图片";

        await TestMouseInput.DoubleClickCenterAsync(first);
        await Task.Delay(250);
        var popup = Application.Current.Windows.OfType<ImageViewerWindow>()
            .FirstOrDefault(w => ReferenceEquals(w.ViewSource, first.Source));
        var foreground = popup != null && TestMouseInput.IsForegroundWindow(popup);
        var ok = popup != null && popup.IsVisible && popup.IsActive && foreground;
        var detail = $"可见={popup?.IsVisible} 激活={popup?.IsActive} 前台={foreground}";
        popup?.Close();
        return $"{(ok ? "PASS" : "FAIL")} 阅读界面双击图片弹窗 {detail}";
    }

    private static IEnumerable<Image> DocumentImages(FlowDocument doc)
    {
        var found = new List<Image>();
        void WalkInlines(IEnumerable<Inline> inlines)
        {
            foreach (var inline in inlines)
            {
                switch (inline)
                {
                    case InlineUIContainer { Child: Image img }:
                        found.Add(img);
                        break;
                    case Span span:
                        WalkInlines(span.Inlines);
                        break;
                    case AnchoredBlock anchored:
                        WalkBlocks(anchored.Blocks);
                        break;
                }
            }
        }
        void WalkBlocks(IEnumerable<Block> blocks)
        {
            foreach (var block in blocks)
            {
                switch (block)
                {
                    case BlockUIContainer { Child: Image bimg }:
                        found.Add(bimg);
                        break;
                    case Paragraph p:
                        WalkInlines(p.Inlines);
                        break;
                    case List list:
                        foreach (var item in list.ListItems) WalkBlocks(item.Blocks);
                        break;
                    case Section section:
                        WalkBlocks(section.Blocks);
                        break;
                    case Table table:
                        foreach (var group in table.RowGroups)
                        foreach (var row in group.Rows)
                        foreach (var cell in row.Cells) WalkBlocks(cell.Blocks);
                        break;
                }
            }
        }
        WalkBlocks(doc.Blocks);
        return found;
    }

    private static FrameworkElement PlainBody(string text) => new TextBox
    {
        Text = text ?? "",
        IsReadOnly = true,
        IsReadOnlyCaretVisible = false,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        BorderThickness = new Thickness(0),
        Background = Brushes.White,
        Padding = new Thickness(18, 14, 14, 12),
        FontSize = 13.5,
        FontFamily = new FontFamily(FontName),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private static FrameworkElement ImageBody(ClipItem item)
    {
        var grid = new Grid { Background = Brushes.White, Margin = new Thickness(18, 14, 18, 12) };
        try
        {
            if (!string.IsNullOrEmpty(item.AssetPath) && File.Exists(item.AssetPath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(item.AssetPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                var image = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly, // 小图不放大，避免糊
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                PrepareImageForPopup(image);
                image.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount < 2) return;
                    ImageViewerWindow.ShowFor(image);
                    e.Handled = true;
                };
                grid.Children.Add(image);
            }
        }
        catch (Exception ex)
        {
            App.Log("阅览框读取图片失败: " + ex.Message);
        }
        if (grid.Children.Count == 0)
            grid.Children.Add(new TextBlock
            {
                Text = "图片附件已不在磁盘上",
                Foreground = Solid("#8A8A96"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        return new ScrollViewer
        {
            Content = grid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Background = Brushes.White
        };
    }

    // ---------- 窗口骨架 ----------

    private static Window Build(Window owner, UIElement head, FrameworkElement body, string hint,
        string closeText, bool pasteEnabled, string pasteTip,
        Func<Task<bool>> onCopy, Action<Window>? onPaste, Action<Window>? onEdit)
    {
        var win = new Window
        {
            Title = "查看内容 · 阅读模式",
            Width = 660,
            Height = 700,
            MinWidth = 460,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            Background = Brushes.White,
            FontFamily = new FontFamily(FontName),
            ShowInTaskbar = false,
        };

        var root = new DockPanel();

        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var foot = new Border
        {
            Background = Solid("#FAFAFB"),
            BorderBrush = Solid("#EDEDF2"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 10, 18, 12)
        };
        var footRow = new DockPanel();
        var hintText = new TextBlock
        {
            Text = hint,
            FontSize = 11,
            Foreground = Solid("#8A8A96"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        DockPanel.SetDock(hintText, Dock.Left);
        footRow.Children.Add(hintText);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0)
        };

        var copyBtn = MakeButton("复制", "\uE8C8", primary: true);
        DemoCopyButton = copyBtn;
        copyBtn.Click += async (_, _) =>
        {
            if (copyBtn.IsEnabled) copyBtn.IsEnabled = false;
            var ok = false;
            try { ok = await onCopy(); }
            catch (Exception ex) { App.Log("阅览框复制失败: " + ex.Message); }
            copyBtn.IsEnabled = true;
            if (!ok) return;
            SetButtonText(copyBtn, "✓ 已复制");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            timer.Tick += (_, _) => { timer.Stop(); SetButtonText(copyBtn, "复制"); };
            timer.Start();
        };
        bar.Children.Add(copyBtn);

        if (pasteEnabled && onPaste != null)
        {
            var pasteBtn = MakeButton("粘贴", "\uE77F", primary: false);
            pasteBtn.ToolTip = pasteTip;
            pasteBtn.Margin = new Thickness(8, 0, 0, 0);
            pasteBtn.Click += (_, _) => onPaste(win);
            bar.Children.Add(pasteBtn);
        }

        if (onEdit != null)
        {
            var editBtn = MakeButton("编辑", "\uE70F", primary: false);
            editBtn.ToolTip = "打开编辑器修改这张卡片";
            editBtn.Margin = new Thickness(8, 0, 0, 0);
            editBtn.Click += (_, _) => onEdit(win);
            bar.Children.Add(editBtn);
        }

        var closeBtn = MakeButton(closeText, "\uE8BB", primary: false);
        closeBtn.Margin = new Thickness(8, 0, 0, 0);
        closeBtn.IsCancel = true;
        closeBtn.Click += (_, _) => win.Close();
        bar.Children.Add(closeBtn);

        DockPanel.SetDock(bar, Dock.Right);
        footRow.Children.Add(bar);
        foot.Child = footRow;
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        root.Children.Add(body);
        win.Content = root;
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
        };
        LastShown = win;
        return win;
    }

    private static UIElement Header(string badge, Brush badgeBg, Brush badgeFg,
        string meta, string title, bool cyan)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 13) };

        var line = new DockPanel();
        var cap = new Border
        {
            Background = badgeBg,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badge, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = badgeFg }
        };
        DockPanel.SetDock(cap, Dock.Left);
        line.Children.Add(cap);
        line.Children.Add(new TextBlock
        {
            Text = meta,
            FontSize = 11.5,
            Foreground = Solid("#8A8A96"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0)
        });
        panel.Children.Add(line);

        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Solid("#1F1F1F"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        });

        return new Border
        {
            Background = Solid(cyan ? "#EAF7F4" : "#F7F7F9"),
            BorderBrush = Solid(cyan ? "#D5ECE7" : "#EDEDF2"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = panel
        };
    }

    private static Button MakeButton(string text, string glyph, bool primary)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        stack.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = primary ? Brushes.White : Solid("#333333")
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = stack,
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = primary ? (Brush)Application.Current.Resources["AccentBrush"] : Brushes.White,
            Foreground = primary ? Brushes.White : Solid("#333333"),
            BorderBrush = primary ? Brushes.Transparent : Solid("#DCDCE4"),
            BorderThickness = new Thickness(primary ? 0 : 1),
        };
        return btn;
    }

    private static void SetButtonText(Button btn, string text)
    {
        if (btn.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock tb)
            tb.Text = text;
    }

    private static SolidColorBrush Solid(string hex) => Theme.Solid(hex);
}
