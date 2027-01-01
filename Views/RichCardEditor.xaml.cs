using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatSnippet.Services;
using Image = System.Windows.Controls.Image;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Size = System.Windows.Size;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;

namespace ChatSnippet.Views;

public partial class RichCardEditor : Window
{
    public Card Result { get; private set; } = new();
    private readonly CardStore _store;
    private bool _syncingTypingState;
    private bool? _typingBold;
    private bool? _typingItalic;
    private bool? _typingUnderline;
    private bool? _typingStrike;
    /// <summary>正在把待输入格式补写到新插入的文字上（避免自触发）</summary>
    private bool _applyingPendingFormat;
    /// <summary>这次插入的文字范围（TextPointer 会跟随内容移动，可延后写格式）</summary>
    private readonly List<PendingTypingFormat> _pendingRanges = new();
    /// <summary>待输入格式绑定的段落：光标移到别的段落（换行、点到别段）就作废</summary>
    /// <summary>待输入格式绑定的段落：光标移到别的段落（换行、点到别段）就作废</summary>
    private Paragraph? _formatParagraph;
    /// <summary>输入法正在组字：此刻改文字属性会让 WPF 组字层校验失败并 FailFast，必须等上屏后再补格式</summary>
    private bool _composing;
    /// <summary>已有一次补写排在队列里</summary>
    private bool _applyQueued;
    private Image? _resizingImage;
    private ImageResizeAdorner? _resizeAdorner;

    /// <summary>一段新插入的文字 + 它在插入当时的格式意图，写格式时按这份快照走。</summary>
    private sealed record PendingTypingFormat(TextRange Range, bool? Bold, bool? Italic, bool? Underline, bool? Strike);

    private bool HasPendingTypingFormat => _typingBold.HasValue || _typingItalic.HasValue
                                           || _typingUnderline.HasValue || _typingStrike.HasValue;

    private void ClearPendingTypingFormat()
    {
        _typingBold = _typingItalic = _typingUnderline = _typingStrike = null;
        _formatParagraph = null;
    }

    public RichCardEditor(CardStore store, Card? existing)
    {
        _store = store;
        InitializeComponent();

        if (existing != null)
        {
            Result = existing;
            DeleteBtn.Visibility = Visibility.Visible;
            // 精确到分钟的更新时间：同一天多人改过时，靠这一行区分先后
            TimeLine.Text = "更新于 " + existing.ExactTime;
            TimeLine.ToolTip = existing.ExactTimeTip;
            TimeLine.Visibility = Visibility.Visible;
            TitleBox.Text = existing.Title;
            Cat1Box.Text = existing.Cat1;
            Cat2Box.Text = existing.Cat2;
            Cat3Box.Text = existing.Cat3;
            KwBox.Text = existing.KeywordsRaw;
            FavBox.IsChecked = existing.Favorite;

            var doc = RichTextConverter.Deserialize(existing.RichXaml)
                      ?? BlocksToDocument(existing.Blocks);
            EditorBox.Document = doc;
        }
        else
        {
            EditorBox.Document = new FlowDocument(new Paragraph(new Run("")));
        }

        EditorBox.Document.PagePadding = new Thickness(0);
        AttachImageResizeHandlers();
        InitCategoryCombos();
        EditorBox.SelectionChanged += (_, _) =>
        {
            if (_syncingTypingState) return;
            // 光标跑到别的段落：之前点的格式不再跟手（换行、点到别段、跳到别处编辑都算结束）
            if (_formatParagraph != null && EditorBox.CaretPosition?.Paragraph != _formatParagraph)
            {
                ClearPendingTypingFormat();
            }
            UpdateToolbarState();
        };
        // 鼠标点到别处：待输入格式失效，同时收起图片调整框；点在图片上时由图片自己接管。
        EditorBox.PreviewMouseDown += (_, e) =>
        {
            ClearPendingTypingFormat();
            if (!IsResizeThumbSource(e.OriginalSource) &&
                FindImageFromEventSource(e.OriginalSource) == null &&
                _resizeAdorner?.IsMouseOver != true)
                RemoveImageResizeAdorner();
        };
        // RichTextBox 会在类处理阶段吞掉图片上的冒泡鼠标事件；用隧道事件并接收已处理事件，保证单击/双击可达。
        EditorBox.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(Editor_PreviewMouseLeftButtonDown), true);
        // 输入法组字期间绝不能改文字属性：WPF 的组字装饰层会对不上，直接 Environment.FailFast
        // 整个进程闪退（事件日志：CompositionAdorner+AttributeRange.AddCompositionLines）。
        // 所以组字开始就挂起，等组字上屏（commit）之后再把格式补到最终文字上。
        TextCompositionManager.AddPreviewTextInputStartHandler(EditorBox, (_, _) => { _composing = true; });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(EditorBox, (_, _) => { _composing = true; });
        TextCompositionManager.AddPreviewTextInputHandler(EditorBox, (_, _) =>
        {
            _composing = false;
            QueueApplyTypingFormat();
        });
        EditorBox.LostKeyboardFocus += (_, _) => { _composing = false; ClearPendingTypingFormat(); };
        // 不再自己插字：交给编辑器原生插入（输入法、粘贴、撤销都走同一条路），
        // 再按 TextChanged 给出的变化区间补写格式，首字即生效。
        EditorBox.TextChanged += OnEditorTextChanged;
        // 粘贴或插入的新图片也补上选中、拖拽调宽与双击精确输入能力
        EditorBox.TextChanged += (_, _) => AttachImageResizeHandlers();
        // 原生纯图片粘贴会生成独立 BlockUIContainer，无法在图片右侧提供行内光标。
        // 在命令隧道阶段接管“仅图片”的剪贴板，改为 InlineUIContainer；图文混合粘贴仍走原生逻辑。
        CommandManager.AddPreviewExecutedHandler(EditorBox, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Paste && TryPasteClipboardImageInline()) e.Handled = true;
        });
        // Ctrl+B / Ctrl+I / Ctrl+U 同样走自实现切换，绕开原生命令无法取消的问题
        EditorBox.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.U) { e.Handled = true; ToggleDecoration(TextDecorationLocation.Underline); }
            else if (e.Key == Key.B) { e.Handled = true; ToggleWeight(); }
            else if (e.Key == Key.I) { e.Handled = true; ToggleStyle(); }
        };
        UpdateToolbarState();
        EditorBox.Focus();
    }

    // ---------- 图片尺寸与查看：单击出现右下角手柄，拖拽等比缩放；双击打开独立图片窗口 ----------
    private void AttachImageResizeHandlers()
    {
        foreach (var img in ImagesInBlocks(EditorBox.Document.Blocks))
        {
            img.Focusable = true;
            img.Cursor = Cursors.Hand;
            img.ToolTip ??= "单击选中，拖动右下角调整大小；双击打开大图";
        }
    }

    private void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsResizeThumbSource(e.OriginalSource) || IsResizeThumbSource(e.Source)) return;

        var img = FindImageFromEventSource(e.OriginalSource)
                  ?? FindImageFromEventSource(e.Source)
                  ?? FindImageAtMousePoint(e);
        if (img == null) return;

        e.Handled = true;
        EditorBox.Focus();
        Image_MouseLeftButtonDown(img, e);
    }

    private static bool IsResizeThumbSource(object? source)
    {
        DependencyObject? current = source as DependencyObject;
        while (current != null)
        {
            if (current is Thumb or ImageResizeAdorner) return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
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

    private Image? FindImageAtMousePoint(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(EditorBox);
        foreach (var img in ImagesInBlocks(EditorBox.Document.Blocks))
        {
            if (img.ActualWidth <= 0 || img.ActualHeight <= 0) continue;
            try
            {
                var bounds = img.TransformToVisual(EditorBox)
                    .TransformBounds(new Rect(0, 0, img.ActualWidth, img.ActualHeight));
                if (bounds.Contains(point)) return img;
            }
            catch (InvalidOperationException)
            {
                // 图片尚未完成布局时 TransformToVisual 不可用，跳过本次命中。
            }
        }
        return null;
    }

    private void Image_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image img) return;
        CollapseEditorSelection();
        if (e.ClickCount >= 2) ImageViewerWindow.ShowFor(img);
        else SelectImage(img);
        e.Handled = true;
    }

    private void CollapseEditorSelection()
    {
        var selection = EditorBox.Selection;
        if (!selection.IsEmpty) selection.Select(selection.End, selection.End);
    }

    private void SelectImage(Image img)
    {
        RemoveImageResizeAdorner();
        EditorBox.UpdateLayout();
        var layer = AdornerLayer.GetAdornerLayer(img) ?? AdornerLayer.GetAdornerLayer(EditorBox);
        if (layer == null) return;
        _resizingImage = img;
        _resizeAdorner = new ImageResizeAdorner(img, EditorBox);
        layer.Add(_resizeAdorner);
    }

    private void RemoveImageResizeAdorner()
    {
        if (_resizingImage != null && _resizeAdorner != null)
            (AdornerLayer.GetAdornerLayer(_resizingImage) ?? AdornerLayer.GetAdornerLayer(EditorBox))?.Remove(_resizeAdorner);
        _resizingImage = null;
        _resizeAdorner = null;
    }

    private static void SetImageSize(Image img, double width)
    {
        var naturalWidth = img.Source?.Width ?? 0;
        var naturalHeight = img.Source?.Height ?? 0;
        if (naturalWidth <= 0 || naturalHeight <= 0) return;
        var target = Math.Clamp(width, 24, 4096);
        img.Width = target;
        img.Height = target * naturalHeight / naturalWidth;
        img.Stretch = Stretch.Uniform;
        img.StretchDirection = StretchDirection.Both;
    }

    internal static (double Width, double Height) ResizeImageForTest(Image img, double width)
    {
        SetImageSize(img, width);
        return (img.Width, img.Height);
    }

    /// <summary>发布产物自测：按已保存卡片的 XamlPackage 结构加载块级图片，再用系统真实鼠标选中和拖拽缩放。</summary>
    internal async Task<string> DemoInsertAndResizeImage(System.Windows.Media.ImageSource source, double width)
    {
        var doc = new FlowDocument(new Section(new Paragraph(new Run("AA"))));
        var section = (Section)doc.Blocks.FirstBlock!;
        var img = new Image { Source = source, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
        SetImageSize(img, width);
        section.Blocks.Add(new BlockUIContainer(img));
        section.Blocks.Add(new Paragraph(new Run("")));

        var saved = RichTextConverter.Serialize(doc);
        var loaded = RichTextConverter.Deserialize(saved) ?? new FlowDocument(new Paragraph(new Run("")));
        EditorBox.Document = loaded;
        EditorBox.Document.PagePadding = new Thickness(0);
        AttachImageResizeHandlers();
        EditorBox.UpdateLayout();
        await Task.Delay(220);
        EditorBox.UpdateLayout();

        var target = ImagesInBlocks(EditorBox.Document.Blocks).FirstOrDefault();
        if (target == null) return "FAIL 反序列化后没有找到图片";
        await TestMouseInput.ClickCenterAsync(target);
        var selected = _resizeAdorner != null;
        var beforeWidth = target.Width;
        var dragged = false;
        if (_resizeAdorner?.ResizeThumbForTest is { } thumb)
        {
            // 从扩大命中区的边缘按下，覆盖真实手工拖拽，而不是只点手柄正中心。
            await TestMouseInput.DragFromOffsetAsync(thumb,
                Math.Max(1, thumb.ActualWidth - 3), thumb.ActualHeight / 2, 120, 80);
            dragged = target.Width > beforeWidth + 40;
        }

        var ratioOk = Math.Abs(target.Height - target.Width * source.Height / source.Width) < 0.5;
        var selectionClear = EditorBox.Selection.IsEmpty;
        var pass = selected && dragged && ratioOk && selectionClear;
        return $"{(pass ? "PASS" : "FAIL")} 选中手柄={selected} 边缘拖拽放大={dragged} " +
               $"无文本选区={selectionClear} 宽={beforeWidth:0.##}->{target.Width:0.##} 高={target.Height:0.##}";
    }

    /// <summary>发布产物自测：真实 Ctrl+V 粘贴图片，随后输入 X，字符必须紧邻图片而不是跑到别处。</summary>
    internal async Task<string> DemoPasteImageCaretAsync(BitmapSource source)
    {
        var oldClipboard = Clipboard.GetDataObject();
        try
        {
            var paragraph = new Paragraph(new Run(""));
            EditorBox.Document = new FlowDocument(paragraph);
            EditorBox.CaretPosition = paragraph.ContentStart;
            EditorBox.Selection.Select(paragraph.ContentStart, paragraph.ContentStart);
            EditorBox.Focus();
            using var bmpStream = new MemoryStream();
            var bmpEncoder = new BmpBitmapEncoder();
            bmpEncoder.Frames.Add(BitmapFrame.Create(source));
            bmpEncoder.Save(bmpStream);
            using var pngStream = new MemoryStream();
            var pngEncoder = new PngBitmapEncoder();
            pngEncoder.Frames.Add(BitmapFrame.Create(source));
            pngEncoder.Save(pngStream);
            Win32Clipboard.SetItems(new[]
            {
                (Win32Clipboard.CF_DIB, bmpStream.ToArray()[14..]),
                (Win32Clipboard.Register("PNG"), pngStream.ToArray())
            });
            EditorBox.Focus();
            Keyboard.Focus(EditorBox);
            await TestMouseInput.PressCtrlVAsync(EditorBox);

            var image = ImagesInBlocks(EditorBox.Document.Blocks).FirstOrDefault();
            var inline = image?.Parent as InlineUIContainer;
            if (image == null || inline == null)
                return $"FAIL 纯图片粘贴应为行内图 父级={image?.Parent?.GetType().Name ?? "无"}";

            EditorBox.UpdateLayout();
            await Task.Delay(120);
            // 用户场景：点击图片右侧、同一垂直位置的空白，光标应落在图片末尾。
            await TestMouseInput.ClickAtOffsetAsync(image, image.ActualWidth + 48, image.ActualHeight / 2);
            var caret = EditorBox.CaretPosition;
            var caretAfterImage = caret.CompareTo(inline.ElementEnd) == 0;
            await TestMouseInput.TypeXAsync(EditorBox);
            var afterImage = new TextRange(inline.ElementEnd, inline.ElementStart.Paragraph!.ContentEnd).Text;
            var typedBesideImage = afterImage.StartsWith("x", StringComparison.OrdinalIgnoreCase);
            var pass = caretAfterImage && typedBesideImage;
            return $"{(pass ? "PASS" : "FAIL")} 结构=行内图 右侧空白光标={caretAfterImage} " +
                   $"输入紧邻图片={typedBesideImage} 图片后文本={afterImage.Replace("\r", "\\r").Replace("\n", "\\n")}";
        }
        finally
        {
            if (oldClipboard != null)
            {
                try { Clipboard.SetDataObject(oldClipboard, true); }
                catch (Exception ex) { App.Log("自测恢复剪贴板失败: " + ex.Message); }
            }
        }
    }

    /// <summary>发布产物自测：双击正文里的第一张图片，必须真正打开独立查看窗口。</summary>
    internal async Task<string> DemoDoubleClickFirstImageAsync()
    {
        var img = ImagesInBlocks(EditorBox.Document.Blocks).FirstOrDefault();
        if (img == null) return "FAIL 编辑器没有图片";
        await TestMouseInput.DoubleClickCenterAsync(img);
        await Task.Delay(250);
        var popup = Application.Current.Windows.OfType<ImageViewerWindow>()
            .FirstOrDefault(w => ReferenceEquals(w.ViewSource, img.Source));
        var foreground = popup != null && TestMouseInput.IsForegroundWindow(popup);
        var ok = popup != null && popup.IsVisible && popup.IsActive && foreground;
        var detail = $"可见={popup?.IsVisible} 激活={popup?.IsActive} 前台={foreground}";
        popup?.Close();
        return $"{(ok ? "PASS" : "FAIL")} 编辑器双击图片弹窗 {detail}";
    }

    private static IEnumerable<Image> ImagesInBlocks(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    foreach (var img in ImagesInInlines(p.Inlines)) yield return img;
                    break;
                case BlockUIContainer buc when buc.Child is Image img:
                    yield return img;
                    break;
                case Section section:
                    foreach (var img in ImagesInBlocks(section.Blocks)) yield return img;
                    break;
                case List list:
                    foreach (var item in list.ListItems)
                    foreach (var img in ImagesInBlocks(item.Blocks)) yield return img;
                    break;
                case Table table:
                    foreach (var group in table.RowGroups)
                    foreach (var row in group.Rows)
                    foreach (var cell in row.Cells)
                    foreach (var img in ImagesInBlocks(cell.Blocks)) yield return img;
                    break;
            }
        }
    }

    private static IEnumerable<Image> ImagesInInlines(IEnumerable<Inline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case InlineUIContainer container when container.Child is Image img:
                    yield return img;
                    break;
                case Span span:
                    foreach (var img in ImagesInInlines(span.Inlines)) yield return img;
                    break;
                case AnchoredBlock anchored:
                    foreach (var img in ImagesInBlocks(anchored.Blocks)) yield return img;
                    break;
            }
        }
    }

    private sealed class ImageResizeAdorner : Adorner
    {
        private readonly Image _image;
        private readonly RichTextBox _editor;
        private readonly Grid _grip;
        private Window? _dragWindow;
        private System.Windows.Point _dragStart;
        private double _dragStartWidth;
        private double _dragStartHeight;
        private bool _dragging;

        internal FrameworkElement ResizeThumbForTest => _grip;

        public ImageResizeAdorner(Image image, RichTextBox editor) : base(image)
        {
            _image = image;
            _editor = editor;
            _grip = new Grid
            {
                Width = 24,
                Height = 24,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeNWSE,
                Focusable = false
            };
            _grip.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(124, 77, 255)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            });
            _grip.MouseLeftButtonDown += OnDragStart;
            _grip.MouseMove += OnDragMove;
            _grip.MouseLeftButtonUp += (_, e) => { EndDrag(); e.Handled = true; };
            _grip.LostMouseCapture += (_, _) => { _dragging = false; _dragWindow = null; };
            _grip.Unloaded += (_, _) => EndDrag();
            AddVisualChild(_grip);
            AddLogicalChild(_grip);
        }

        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            var window = Window.GetWindow(_image);
            if (window == null) return;

            // 清除 RichTextBox 原生选区，避免蓝色选区与图片缩放同时进行。
            if (!_editor.Selection.IsEmpty)
                _editor.Selection.Select(_editor.Selection.End, _editor.Selection.End);

            _dragWindow = window;
            _dragStart = e.GetPosition(window);
            _dragStartWidth = !double.IsNaN(_image.Width) && _image.Width > 0 ? _image.Width : _image.ActualWidth;
            _dragStartHeight = !double.IsNaN(_image.Height) && _image.Height > 0 ? _image.Height : _image.ActualHeight;
            _dragging = _grip.CaptureMouse();
            e.Handled = true;
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _dragWindow == null) return;
            var point = e.GetPosition(_dragWindow);
            var dx = point.X - _dragStart.X;
            var dy = point.Y - _dragStart.Y;
            var widthFromX = _dragStartWidth + dx;
            var widthFromY = _dragStartHeight > 0
                ? (_dragStartHeight + dy) * _dragStartWidth / _dragStartHeight
                : widthFromX;
            // 横向或纵向拖动都可调图，采用变化更明显的轴，始终等比。
            var width = Math.Abs(widthFromX - _dragStartWidth) >= Math.Abs(widthFromY - _dragStartWidth)
                ? widthFromX : widthFromY;
            SetImageSize(_image, width);
            InvalidateArrange();
            e.Handled = true;
        }

        private void EndDrag()
        {
            _dragging = false;
            _dragWindow = null;
            if (_grip.IsMouseCaptured) _grip.ReleaseMouseCapture();
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _grip;

        protected override Size MeasureOverride(Size constraint)
        {
            _grip.Measure(constraint);
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _grip.Arrange(new Rect(Math.Max(0, finalSize.Width - 12), Math.Max(0, finalSize.Height - 12), 24, 24));
            return finalSize;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var accent = new SolidColorBrush(Color.FromRgb(124, 77, 255));
            drawingContext.DrawRectangle(null, new Pen(accent, 2),
                new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
        }
    }

    // ---------- 工具栏状态高亮：光标/选区处于哪种格式，对应图标变深紫底白字 ----------

    private static void SetActive(Button b, bool on) => b.Tag = on ? "Active" : null;

    private void UpdateToolbarState()
    {
        try
        {
            var sel = EditorBox.Selection;
            var para = EditorBox.CaretPosition.Paragraph;

            var collapsed = sel.IsEmpty;
            var boldNow = sel.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight fw && fw.ToOpenTypeWeight() >= 600;
            var italicNow = sel.GetPropertyValue(TextElement.FontStyleProperty) is System.Windows.FontStyle fs && fs == FontStyles.Italic;
            SetActive(BoldBtn, collapsed && _typingBold.HasValue ? _typingBold.Value : boldNow);
            SetActive(ItalicBtn, collapsed && _typingItalic.HasValue ? _typingItalic.Value : italicNow);

            var deco = sel.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
            var underlineNow = deco != null && deco.Any(d => d.Location == TextDecorationLocation.Underline);
            var strikeNow = deco != null && deco.Any(d => d.Location == TextDecorationLocation.Strikethrough);
            SetActive(UnderlineBtn, collapsed && _typingUnderline.HasValue ? _typingUnderline.Value : underlineNow);
            SetActive(StrikeBtn, collapsed && _typingStrike.HasValue ? _typingStrike.Value : strikeNow);

            // 光标位于列表项内时，按列表标记类型高亮有序/无序
            var list = (para?.Parent as ListItem)?.Parent as List;
            SetActive(OlBtn, list?.MarkerStyle == TextMarkerStyle.Decimal);
            SetActive(UlBtn, list != null && list.MarkerStyle != TextMarkerStyle.Decimal);

            SetActive(QuoteBtn, para != null && para.BorderThickness.Left > 0);
            SetActive(CodeBtn, sel.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f
                              && f.Source.Contains("Consolas"));

            // 光标处于链接范围内
            var caret = EditorBox.CaretPosition;
            var inLink = para != null && para.Inlines.OfType<Hyperlink>().Any(h =>
                caret.CompareTo(h.ContentStart) >= 0 && caret.CompareTo(h.ContentEnd) <= 0);
            SetActive(LinkBtn, inLink);
        }
        catch { /* 状态刷新失败不影响编辑 */ }
    }

    // ---------- 三级分类联动：下拉选已有分类，也可直接输入新分类 ----------
    private void InitCategoryCombos()
    {
        Cat1Box.ItemsSource = Cats(c => c.Cat1);
        RefreshCat2Items();
        RefreshCat3Items();
        Cat1Box.SelectionChanged += (_, _) => { RefreshCat2Items(); RefreshCat3Items(); };
        Cat2Box.SelectionChanged += (_, _) => RefreshCat3Items();
        Cat1Box.DropDownOpened += (_, _) => Cat1Box.ItemsSource = Cats(c => c.Cat1);
        Cat2Box.DropDownOpened += (_, _) => RefreshCat2Items();
        Cat3Box.DropDownOpened += (_, _) => RefreshCat3Items();
    }

    private List<string> Cats(Func<Card, string> select, Func<Card, bool>? where = null)
        => _store.Cards.Where(where ?? (_ => true)).Select(select)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s).ToList();

    private void RefreshCat2Items()
    {
        var c1 = Cat1Box.Text.Trim();
        Cat2Box.ItemsSource = Cats(c => c.Cat2, c => c.Cat1 == c1);
    }

    private void RefreshCat3Items()
    {
        var c1 = Cat1Box.Text.Trim();
        var c2 = Cat2Box.Text.Trim();
        Cat3Box.ItemsSource = Cats(c => c.Cat3, c => c.Cat1 == c1 && c.Cat2 == c2);
    }

    /// <summary>旧 blocks 卡片转成 FlowDocument，打开即升级为富文本（顺带把回读正文里的 Markdown 字体记号还原成真实格式）</summary>
    private static FlowDocument BlocksToDocument(IEnumerable<ContentBlock> blocks)
    {
        var doc = MarkdownDoc.Build(blocks, 480);
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run("")));
        return doc;
    }

    private static Image? LoadImage(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            var img = new Image { Source = bmp, Stretch = Stretch.Uniform };
            img.Width = Math.Min(480, bmp.Width);
            return img;
        }
        catch { return null; }
    }

    // ---------- 工具栏 ----------

    // ---------- 代码块：独立编辑框（参考飞书代码块） ----------

    private static readonly string[] CodeLanguages =
    {
        "Plain Text", "C#", "PowerShell", "Python", "JavaScript", "TypeScript",
        "Java", "Go", "SQL", "JSON", "XML / HTML", "Bash", "Markdown", "C / C++"
    };

    /// <summary>打开代码块编辑浮层；正文有选中文字时带进来继续编辑</summary>
    private void InsertCode_Click(object sender, RoutedEventArgs e) => OpenCodeComposer();

    internal void OpenCodeComposer()
    {
        var sel = EditorBox.Selection;
        CodeBox.Text = sel.IsEmpty ? "" : sel.Text.TrimEnd('\r', '\n');
        if (LangBox.Items.Count == 0) LangBox.ItemsSource = CodeLanguages;
        if (LangBox.SelectedIndex < 0) LangBox.SelectedIndex = 0;
        WrapToggle.IsChecked = false;
        ApplyCodeWrap(false);
        UpdateLineNumbers();
        CodeOverlay.Visibility = Visibility.Visible;
        CodeBox.Focus();
        CodeBox.CaretIndex = CodeBox.Text.Length;
        CodeBox.ScrollToEnd();
        UpdateLineNumbers();
    }

    /// <summary>取消换行 = 关闭自动换行，长行改为横向滚动</summary>
    private void ApplyCodeWrap(bool noWrap)
    {
        CodeBox.TextWrapping = noWrap ? TextWrapping.NoWrap : TextWrapping.Wrap;
        CodeBox.HorizontalScrollBarVisibility = noWrap ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        WrapToggle.Content = noWrap ? "↩ 自动换行" : "↩ 取消换行";
    }

    private void WrapToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplyCodeWrap(WrapToggle.IsChecked == true);
        CodeBox.Focus();
    }

    private void CopyCode_Click(object sender, RoutedEventArgs e)
    {
        var text = CodeBox.Text ?? "";
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
            CopyCodeBtn.Content = "✓ 已复制";
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CopyCodeBtn.Content = "⧉ 复制";
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "复制失败：" + ex.Message, "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        CodeBox.Focus();
    }

    private void CodeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (LineNumbers == null) return;
        UpdateLineNumbers();
    }

    private void CodeBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (LineNumbers == null) return;
        try { LineNumbers.ScrollToVerticalOffset(e.VerticalOffset); } catch { /* 行号滚动失败不影响输入 */ }
    }

    /// <summary>行号随内容与空行数量刷新</summary>
    private void UpdateLineNumbers()
    {
        var text = CodeBox.Text ?? "";
        var count = 1;
        foreach (var ch in text)
            if (ch == '\n') count++;
        LineNumbers.Text = string.Join("\n", Enumerable.Range(1, Math.Max(1, count)));
    }

    private void CodeOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseCodeComposer(); e.Handled = true; }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            InsertCodeFromComposer();
            e.Handled = true;
        }
    }

    private void CodeInsert_Click(object sender, RoutedEventArgs e) => InsertCodeFromComposer();

    private void CodeCancel_Click(object sender, RoutedEventArgs e) => CloseCodeComposer();

    private void InsertCodeFromComposer()
    {
        var code = CodeBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(code))
        {
            CodeBox.Focus();
            return;
        }
        var language = LangBox.SelectedItem as string ?? "Plain Text";
        CloseCodeComposer();
        InsertCodeBlockCore(code, language);
        EditorBox.Focus();
    }

    internal void CloseCodeComposer()
    {
        CodeOverlay.Visibility = Visibility.Collapsed;
        EditorBox.Focus();
    }

    /// <summary>
    /// 代码写入正文：非 Plain Text 时先加一行语言标签，再插入灰底等宽代码块（内部用 LineBreak 换行），
    /// 块后补一个空段落方便继续输入。
    /// </summary>
    internal Paragraph InsertCodeBlockCore(string code, string language = "Plain Text")
    {
        var normalized = (code ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        var codeBackground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7F8FA"));
        var codePara = new Paragraph
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            Background = codeBackground,
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E3E4EA")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 2, 0, 6),
            TextAlignment = TextAlignment.Left
        };
        var lines = normalized.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) codePara.Inlines.Add(new LineBreak());
            // Run 也带底色：RTF / HTML 剪贴板里同样呈现灰底代码块
            codePara.Inlines.Add(new Run(lines[i]) { Background = codeBackground });
        }

        var blocks = new List<Block>();
        if (!string.IsNullOrEmpty(language) && language != "Plain Text")
        {
            blocks.Add(new Paragraph(new Run(language))
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 10,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F9C")),
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        blocks.Add(codePara);
        InsertBlocksAtCaret(blocks);
        return codePara;
    }

    /// <summary>在光标处插入块级内容：光标所在段落为空时用它替换，插入后补一个空段落并落光标</summary>
    private void InsertBlocksAtCaret(IReadOnlyList<Block> blocks)
    {
        if (blocks.Count == 0) return;
        var sel = EditorBox.Selection;
        if (!sel.IsEmpty) sel.Text = "";

        var caret = EditorBox.CaretPosition;
        var para = caret.Paragraph;
        BlockCollection? target = para?.Parent switch
        {
            FlowDocument d => d.Blocks,
            Section s => s.Blocks,
            ListItem li => li.Blocks,
            TableCell tc => tc.Blocks,
            _ => null
        };

        var tail = new Paragraph(new Run(""));
        if (para == null || target == null)
        {
            foreach (var b in blocks) EditorBox.Document.Blocks.Add(b);
            EditorBox.Document.Blocks.Add(tail);
        }
        else
        {
            var paraText = new TextRange(para.ContentStart, para.ContentEnd).Text.Trim('\r', '\n', ' ', '\u00A0');
            var hasObject = para.Inlines.OfType<InlineUIContainer>().Any();
            if (string.IsNullOrEmpty(paraText) && !hasObject)
            {
                foreach (var b in blocks) target.InsertBefore(para, b);
                target.Remove(para);
            }
            else
            {
                Block anchor = para;
                foreach (var b in blocks)
                {
                    target.InsertAfter(anchor, b);
                    anchor = b;
                }
            }
            target.InsertAfter(blocks[^1], tail);
        }

        var end = tail.ContentStart;
        EditorBox.CaretPosition = end;
        EditorBox.Selection.Select(end, end);
        UpdateToolbarState();
    }

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif|全部文件|*.*",
            Multiselect = false
        };
        if (ofd.ShowDialog(this) != true) return;

        var img = LoadImage(ofd.FileName);
        if (img == null)
        {
            System.Windows.MessageBox.Show(this, "图片加载失败", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 在光标处插入行内图片，可位于段落中间
        var container = new InlineUIContainer(img, EditorBox.CaretPosition);
        EditorBox.CaretPosition = container.ElementEnd;
        EditorBox.Focus();
    }

    private void InsertLink_Click(object sender, RoutedEventArgs e)
    {
        // 弹窗输入显示名 + 链接地址；有选中文字时带进显示文字，便于直接给选中内容加链接
        var selected = EditorBox.Selection.IsEmpty ? "" : EditorBox.Selection.Text.TrimEnd('\r', '\n');
        var input = LinkDialog.Show(this, selected);
        if (input == null) return;
        var (text, url) = input.Value;
        if (string.IsNullOrWhiteSpace(url)) return;
        if (string.IsNullOrWhiteSpace(text)) text = url;
        if (!url.Contains("://")) url = "https://" + url;

        try
        {
            InsertLinkCore(text, url);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "插入链接失败：" + ex.Message, "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        EditorBox.Focus();
    }

    /// <summary>
    /// 链接插入核心：与段落无关的定位方式。
    /// 同一段落内选中文字且显示文字与选区一致时，直接给选区套链接；
    /// 其余情况（光标在段落中间/行尾/行首、跨段落选区）清空选区后在光标处切分 Run 插入链接元素。
    /// </summary>
    internal Hyperlink InsertLinkCore(string text, string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        var sel = EditorBox.Selection;
        var selText = sel.IsEmpty ? "" : sel.Text.TrimEnd('\r', '\n');
        var sameParagraph = !sel.IsEmpty && sel.Start.Paragraph != null && sel.Start.Paragraph == sel.End.Paragraph;

        // 1) 选中文字即链接文字：直接套链接，保留原有文字与格式
        if (sameParagraph && string.Equals(selText, text, StringComparison.Ordinal))
        {
            var overSelection = new Hyperlink(sel.Start, sel.End);
            StyleLink(overSelection, uri);
            var after = overSelection.ElementEnd;
            EditorBox.Selection.Select(after, after);
            UpdateToolbarState();
            return overSelection;
        }

        // 2) 其余情况：清空选区（含跨段落选区），在光标处插入独立的链接元素
        if (!sel.IsEmpty) sel.Text = "";
        var link = CreateLink(text, uri);
        InsertInlineAtCaret(link);
        UpdateToolbarState();
        return link;
    }

    private static void StyleLink(Hyperlink link, Uri uri)
    {
        link.NavigateUri = uri;
        link.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0563C1"));
        link.TextDecorations = TextDecorations.Underline;
        link.ToolTip = uri.AbsoluteUri;
    }

    private static Hyperlink CreateLink(string text, Uri uri)
    {
        var link = new Hyperlink(new Run(text));
        StyleLink(link, uri);
        return link;
    }

    /// <summary>
    /// 在光标处插入内联元素：把光标所在 Run 按光标位置一分为二，
    /// 不依赖 GetPositionAtOffset 反推起点，因此不会出现「start/end 不在同一 Paragraph」。
    /// </summary>
    private void InsertInlineAtCaret(Inline inline)
    {
        var caret = EditorBox.CaretPosition;
        var para = caret.Paragraph;
        if (para == null)
        {
            para = new Paragraph();
            EditorBox.Document.Blocks.Add(para);
            para.Inlines.Add(inline);
            MoveCaretAfter(inline);
            return;
        }

        var run = caret.Parent as Run
                  ?? caret.GetAdjacentElement(LogicalDirection.Backward) as Run
                  ?? caret.GetAdjacentElement(LogicalDirection.Forward) as Run;

        // 光标落在空段落 / 图片等对象旁：直接追加到段末
        if (run == null)
        {
            para.Inlines.Add(inline);
            MoveCaretAfter(inline);
            return;
        }

        // 向上找到直接挂在段落上的顶层内联（Run 可能被 Span / Hyperlink 包着）
        Inline top = run;
        while (top.Parent is Span parentSpan) top = parentSpan;

        if (top.Parent is not Paragraph owner)
        {
            para.Inlines.Add(inline);
            MoveCaretAfter(inline);
            return;
        }

        var inlines = owner.Inlines;
        if (top is Run topRun && ReferenceEquals(top, run))
        {
            var offset = topRun.ContentStart.GetOffsetToPosition(caret);
            if (offset >= 0 && offset <= topRun.Text.Length)
            {
                var before = topRun.Text[..offset];
                var after = topRun.Text[offset..];

                if (before.Length > 0)
                {
                    var beforeRun = CloneRunFormat(topRun);
                    beforeRun.Text = before;
                    inlines.InsertBefore(topRun, beforeRun);
                }
                if (after.Length > 0)
                {
                    var afterRun = CloneRunFormat(topRun);
                    afterRun.Text = after;
                    inlines.InsertAfter(topRun, afterRun);
                }
                inlines.InsertAfter(topRun, inline);
                inlines.Remove(topRun);
                MoveCaretAfter(inline);
                return;
            }
        }

        // 嵌套结构（链接套链接等）：按光标与顶层元素的相对位置放在它前/后
        if (caret.CompareTo(top.ContentStart) <= 0) inlines.InsertBefore(top, inline);
        else inlines.InsertAfter(top, inline);
        MoveCaretAfter(inline);
    }

    private static Run CloneRunFormat(Run source) => new()
    {
        FontFamily = source.FontFamily,
        FontSize = source.FontSize,
        FontWeight = source.FontWeight,
        FontStyle = source.FontStyle,
        FontStretch = source.FontStretch,
        Foreground = source.Foreground,
        Background = source.Background,
        TextDecorations = source.TextDecorations
    };

    private bool TryPasteClipboardImageInline()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return false;
            var data = Clipboard.GetDataObject();
            if (data == null || Clipboard.ContainsText() || Clipboard.ContainsFileDropList()
                || data.GetDataPresent(DataFormats.Rtf) || data.GetDataPresent(DataFormats.Html)
                || data.GetDataPresent(DataFormats.Xaml) || data.GetDataPresent(DataFormats.XamlPackage))
                return false; // 保留 Word、网页和卡片自身的图文混排粘贴。

            var source = Clipboard.GetImage();
            if (source == null) return false;
            if (!EditorBox.Selection.IsEmpty) EditorBox.Selection.Text = "";
            var image = new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.Both
            };
            var container = new InlineUIContainer(image, EditorBox.CaretPosition);
            MoveCaretAfter(container);
            AttachImageResizeHandlers();
            EditorBox.Focus();
            return true;
        }
        catch (Exception ex)
        {
            App.Log("行内图片粘贴失败，回退原生粘贴: " + ex.Message);
            return false;
        }
    }

    private void MoveCaretAfter(Inline inline)
    {
        var pos = inline.ElementEnd;
        EditorBox.CaretPosition = pos;
        EditorBox.Selection.Select(pos, pos);
    }

    private TextDecorationCollection EffectiveTypingDecorations(TextDecorationCollection? current)
        => EffectiveDecorations(current, _typingUnderline, _typingStrike);

    // 写格式时用的是「这段文字当时的格式意图」快照，不是当前工具栏状态，
    // 否则延后补写会把先前的文字按后来的开关改掉。
    private static TextDecorationCollection EffectiveDecorations(TextDecorationCollection? current, bool? underline, bool? strike)
    {
        var next = new TextDecorationCollection();
        if (current != null)
        {
            foreach (var d in current)
            {
                if (d.Location == TextDecorationLocation.Underline && underline.HasValue) continue;
                if (d.Location == TextDecorationLocation.Strikethrough && strike.HasValue) continue;
                next.Add(d);
            }
        }
        if (underline == true) next.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
        if (strike == true) next.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
        return next;
    }

    /// <summary>
    /// 打字后补写待输入格式：文字由编辑器原生插入（顺序、输入法、粘贴、撤销都不受干扰），
    /// 再按 TextChanged 给出的变化区间精确写入格式，第一个字符就带上。
    /// </summary>
    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_applyingPendingFormat || !HasPendingTypingFormat) return;
        var doc = EditorBox.Document;
        foreach (var change in e.Changes)
        {
            if (change.AddedLength <= 0) continue;
            // 优先用光标反推：原生插入后光标就在新文字后面，往前退 AddedLength 就是这次插入的区间。
            // TextChange.Offset 的基准（整篇文档 / 段落）在不同结构下不一致，只能当兜底。
            TextPointer? start = null;
            TextPointer? end = null;
            var caret = EditorBox.CaretPosition;
            if (caret != null)
            {
                var s = caret.GetPositionAtOffset(-change.AddedLength, LogicalDirection.Backward);
                if (s != null && s.CompareTo(caret) < 0 && new TextRange(s, caret).Text.Length == change.AddedLength)
                {
                    start = s;
                    end = caret;
                }
            }
            if (start == null || end == null)
            {
                // 兜底只用于「光标所在段落内的变化」（输入法组字会反复替换同一段文字）。
                // 整段插入、代码块插入这类结构变化不在光标处，按打字处理会把格式写到没参与编辑的文字上。
                var caretPara = EditorBox.CaretPosition?.Paragraph;
                var basePos = caretPara?.ContentStart ?? doc.ContentStart;
                var s2 = basePos.GetPositionAtOffset(change.Offset, LogicalDirection.Forward);
                var e2 = basePos.GetPositionAtOffset(change.Offset + change.AddedLength, LogicalDirection.Backward);
                if (s2 != null && e2 != null && s2.CompareTo(e2) < 0
                    && new TextRange(s2, e2).Start.Paragraph == caretPara)
                {
                    start = s2;
                    end = e2;
                }
                else
                {
                    // 兜底 2：相对整篇文档，同样要求落在光标所在段落
                    var s3 = doc.ContentStart.GetPositionAtOffset(change.Offset, LogicalDirection.Forward);
                    var e3 = doc.ContentStart.GetPositionAtOffset(change.Offset + change.AddedLength, LogicalDirection.Backward);
                    if (s3 == null || e3 == null || s3.CompareTo(e3) >= 0 || new TextRange(s3, e3).Start.Paragraph != caretPara) continue;
                    start = s3;
                    end = e3;
                }
            }
            if (Environment.GetEnvironmentVariable("CHATSNIPPET_FMT_DEBUG") == "1")
            {
                var dbg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "fmt_debug.txt");
                System.IO.File.AppendAllText(dbg, $"[change] offset={change.Offset} added={change.AddedLength} caretChar={EditorBox.CaretPosition?.GetOffsetToPosition(doc.ContentStart)} 选区文本=「{new TextRange(start, end).Text}」\n");
            }
            _pendingRanges.Add(new PendingTypingFormat(new TextRange(start, end), _typingBold, _typingItalic, _typingUnderline, _typingStrike));
        }
        if (_pendingRanges.Count == 0) return;
        QueueApplyTypingFormat();
    }

    /// <summary>排一次补写（Normal 优先级，早于渲染）。输入法组字期间只挂起，等上屏事件再排。</summary>
    private void QueueApplyTypingFormat()
    {
        if (_applyQueued || _composing || !HasPendingTypingFormat) return;
        _applyQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _applyQueued = false;
            if (_composing) return; // 组字还没上屏，等上屏事件再来
            var items = _pendingRanges.ToList();
            _pendingRanges.Clear();
            ApplyFormatToRanges(items);
        }), System.Windows.Threading.DispatcherPriority.Normal);
    }

    private void ApplyFormatToRanges(List<PendingTypingFormat> items)
    {
        if (_applyingPendingFormat) return;
        _applyingPendingFormat = true;
        try
        {
            foreach (var item in items)
            {
                // 按段落拆开再写：跨段落区间的末尾是段落符，不是 Inline，写 Inline 属性会抛异常。
                foreach (var range in SplitByParagraph(item.Range))
                {
                    try { ApplyOneRange(range, item); }
                    catch (Exception ex) { App.Log($"格式补写失败: {ex.Message}"); }
                }
            }
            UpdateToolbarState();
        }
        finally { _applyingPendingFormat = false; }
    }

    private static void ApplyOneRange(TextRange range, PendingTypingFormat item)
    {
        if (range.IsEmpty || string.IsNullOrEmpty(range.Text)) return;
        if (item.Bold.HasValue)
            range.ApplyPropertyValue(TextElement.FontWeightProperty, item.Bold.Value ? FontWeights.Bold : FontWeights.Normal);
        if (item.Italic.HasValue)
            range.ApplyPropertyValue(TextElement.FontStyleProperty, item.Italic.Value ? FontStyles.Italic : FontStyles.Normal);
        if (item.Underline.HasValue || item.Strike.HasValue)
        {
            var decorations = EffectiveDecorations(
                range.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection,
                item.Underline, item.Strike);
            range.ApplyPropertyValue(Inline.TextDecorationsProperty, decorations.Count > 0 ? decorations : null);
        }
    }

    /// <summary>把可能跨段落的区间按段落切开，段落符（\r\n）本身不属于任何 Inline，必须排除。</summary>
    private static IEnumerable<TextRange> SplitByParagraph(TextRange range)
    {
        var pos = range.Start;
        var end = range.End;
        var guard = 0;
        while (pos != null && pos.CompareTo(end) < 0 && guard++ < 500)
        {
            var paraEnd = pos.Paragraph?.ContentEnd;
            var segEnd = paraEnd != null && paraEnd.CompareTo(end) < 0 ? paraEnd : end;
            if (segEnd.CompareTo(pos) > 0) yield return new TextRange(pos, segEnd);
            if (segEnd.CompareTo(end) >= 0) break;
            var next = segEnd.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next == null || next.CompareTo(segEnd) <= 0) break;
            pos = next;
        }
    }

    /// <summary>
    /// 下划线/删除线统一切换：不依赖 WPF 原生 ToggleUnderline（混合选区下无法取消的已知问题）。
    /// 保留另一种装饰（下划线和删除线可共存），全部移除时写 null 彻底清除。
    /// </summary>
    private void ToggleDecoration(TextDecorationLocation location)
    {
        _syncingTypingState = true;
        try
        {
            EditorBox.Focus();
            var sel = EditorBox.Selection;
            var collapsed = sel.IsEmpty;
            var current = sel.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
            var effective = EffectiveTypingDecorations(current);
            var has = effective.Any(d => d.Location == location);
            var enable = !has;

            TextDecorationCollection next;
            if (collapsed)
            {
                if (location == TextDecorationLocation.Underline) _typingUnderline = enable;
                else _typingStrike = enable;
                _formatParagraph = EditorBox.CaretPosition?.Paragraph;
                next = EffectiveTypingDecorations(effective);
            }
            else
            {
                ClearPendingTypingFormat();
                next = new TextDecorationCollection();
                foreach (var d in effective.Where(d => d.Location != location)) next.Add(d);
                if (enable) next.Add(new TextDecoration { Location = location });
            }
            sel.ApplyPropertyValue(Inline.TextDecorationsProperty, next.Count > 0 ? next : null);
            UpdateToolbarState();
        }
        finally { _syncingTypingState = false; }
    }

    /// <summary>
    /// 加粗切换：有选区时直接写选区属性（原生 ToggleBold 在跨 Inline / 混合格式选区上无法取消）。
    /// 空选区时写插入点属性 = 切换后续输入的格式，立即生效，不再依赖原生输入态命令。
    /// 混合选区第一次统一加粗、第二次全部取消。
    /// </summary>
    private void Bold_Click(object sender, RoutedEventArgs e) => ToggleWeight();

    private void ToggleWeight()
    {
        _syncingTypingState = true;
        try
        {
            EditorBox.Focus();
            var sel = EditorBox.Selection;
            var collapsed = sel.IsEmpty;
            var cur = sel.GetPropertyValue(TextElement.FontWeightProperty);
            var currentBold = cur is FontWeight fw && fw.ToOpenTypeWeight() >= 600;
            var isBold = collapsed && _typingBold.HasValue ? _typingBold.Value : currentBold;
            var enable = !isBold;
            if (collapsed) { _typingBold = enable; _formatParagraph = EditorBox.CaretPosition?.Paragraph; }
            else ClearPendingTypingFormat();
            sel.ApplyPropertyValue(TextElement.FontWeightProperty, enable ? FontWeights.Bold : FontWeights.Normal);
            UpdateToolbarState();
        }
        finally { _syncingTypingState = false; }
    }

    /// <summary>斜体切换：同加粗，空选区切换输入格式，有选区直接切换选区</summary>
    private void Italic_Click(object sender, RoutedEventArgs e) => ToggleStyle();

    private void ToggleStyle()
    {
        _syncingTypingState = true;
        try
        {
            EditorBox.Focus();
            var sel = EditorBox.Selection;
            var collapsed = sel.IsEmpty;
            var cur = sel.GetPropertyValue(TextElement.FontStyleProperty);
            var currentItalic = cur is System.Windows.FontStyle fs && fs == FontStyles.Italic;
            var isItalic = collapsed && _typingItalic.HasValue ? _typingItalic.Value : currentItalic;
            var enable = !isItalic;
            if (collapsed) { _typingItalic = enable; _formatParagraph = EditorBox.CaretPosition?.Paragraph; }
            else ClearPendingTypingFormat();
            sel.ApplyPropertyValue(TextElement.FontStyleProperty, enable ? FontStyles.Italic : FontStyles.Normal);
            UpdateToolbarState();
        }
        finally { _syncingTypingState = false; }
    }

    private void Underline_Click(object sender, RoutedEventArgs e) => ToggleDecoration(TextDecorationLocation.Underline);

    private void Strike_Click(object sender, RoutedEventArgs e) => ToggleDecoration(TextDecorationLocation.Strikethrough);

    /// <summary>引用：当前/选中段落在「左侧竖线 + 浅紫底」引用样式与普通段落间切换</summary>
    private void Quote_Click(object sender, RoutedEventArgs e)
    {
        var sel = EditorBox.Selection;
        var first = sel.Start.Paragraph ?? EditorBox.CaretPosition.Paragraph;
        if (first == null) return;
        var last = sel.End.Paragraph ?? first;
        var quoted = first.BorderThickness.Left > 0;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B9B3E8"));
        var bg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5F4FB"));
        var p = first;
        while (p != null)
        {
            if (quoted)
            {
                p.BorderThickness = new Thickness(0);
                p.BorderBrush = null;
                p.Background = null;
                p.Padding = new Thickness(0);
            }
            else
            {
                p.BorderThickness = new Thickness(3, 0, 0, 0);
                p.BorderBrush = brush;
                p.Background = bg;
                p.Padding = new Thickness(8, 4, 8, 4);
            }
            if (p == last) break;
            p = p.NextBlock as Paragraph;
        }
        EditorBox.Focus();
    }

    // ---------- 保存 ----------

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCard()) return;
        Close();
    }

    /// <summary>把界面上填的内容写进卡片并落库；返回是否成功（标题空则失败）</summary>
    private bool SaveCard()
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrEmpty(title))
        {
            System.Windows.MessageBox.Show(this, "请填写标题", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        Result.Title = title;
        Result.Cat1 = Cat1Box.Text.Trim();
        Result.Cat2 = Cat2Box.Text.Trim();
        Result.Cat3 = Cat3Box.Text.Trim();
        Result.KeywordsRaw = KwBox.Text.Trim();
        Result.Favorite = FavBox.IsChecked == true;
        Result.UpdatedAt = DateTime.Now;

        Result.RichXaml = RichTextConverter.Serialize(EditorBox.Document);
        Result.PlainText = RichTextConverter.ToPlainText(EditorBox.Document);
        Result.Blocks = new(); // 富文本正文为准，清空旧块避免双份内容

        if (!CardSignature.Apply(this, Result)) return false;
        _store.Save(Result);
        _store.Reload();
        return true;
    }

    /// <summary>上传：先保存当前编辑内容，再把这张卡直接写入飞书正式表</summary>
    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCard()) return;
        UploadBtn.IsEnabled = false;
        var old = UploadBtn.Content;
        UploadBtn.Content = "上传中";
        try
        {
            await CardUpload.UploadAsync(this, _store, Result);
        }
        finally
        {
            UploadBtn.Content = old;
            UploadBtn.IsEnabled = true;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Result.Id == 0) return;
        if (System.Windows.MessageBox.Show(this, $"确定删除卡片「{Result.Title}」？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _store.Delete(Result.Id);
        _store.Reload();
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- 自测钩子（仅 --e2e-newcard 使用，模拟用户填标题正文后点保存） ----------

    internal Card? TestFillAndSave(string title, string body, string cat1)
    {
        TitleBox.Text = title;
        Cat1Box.Text = cat1;
        EditorBox.Document.Blocks.Clear();
        EditorBox.Document.Blocks.Add(new Paragraph(new Run(body)));
        var prev = CardSignature.Suppress;
        CardSignature.Suppress = true; // 自测路径没有人可签名
        try { Save_Click(this, new RoutedEventArgs()); }
        finally { CardSignature.Suppress = prev; }
        return Result;
    }
}
