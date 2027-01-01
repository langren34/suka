using System.IO;
using System.Windows;
using Application = System.Windows.Application;

namespace ChatSnippet;

public partial class App : Application
{
    /// <summary>产品显示名称（窗口标题、托盘提示、关于页统一用它）</summary>
    public const string DisplayName = "速卡";
    public const string DisplayNameFull = "速卡 · 聊天速查";

    private static System.Windows.Media.ImageSource? _appIcon;

    /// <summary>窗口图标（256 的 PNG，Windows 会自行缩放）</summary>
    public static System.Windows.Media.ImageSource? AppIcon
    {
        get
        {
            if (_appIcon != null) return _appIcon;
            try
            {
                var img = new System.Windows.Media.Imaging.BitmapImage(
                    new Uri("pack://application:,,,/Assets/app.png", UriKind.Absolute));
                img.Freeze();
                _appIcon = img;
            }
            catch { /* 图标缺失不影响运行 */ }
            return _appIcon;
        }
    }

    /// <summary>托盘图标（取 ico 里的 32 寸）</summary>
    public static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
            if (res?.Stream != null) return new System.Drawing.Icon(res.Stream, 32, 32);
        }
        catch { /* 回退到系统默认图标 */ }
        return System.Drawing.SystemIcons.Application;
    }

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "log.txt");

    private const long LogMaxBytes = 5 * 1024 * 1024;

    /// <summary>自测用：把 FlowDocument 转成 RichXaml 再解析回来，打印每段文字与段内图片数（--rich-para-test）</summary>
    private static void ReportRich(System.Windows.Documents.FlowDocument doc, string tag, string assets,
        System.Text.StringBuilder report)
    {
        var xaml = Services.RichTextConverter.Serialize(doc);
        var (paras, images) = Services.FeishuCardJson.ParseRich(xaml, assets);
        report.AppendLine($"[{tag}] 段落 {paras.Count} 图 {images.Count}");
        for (var i = 0; i < paras.Count; i++)
        {
            var text = string.Concat(paras[i].runs.Select(r => r.t));
            report.AppendLine($"   段{i}: \"{text}\" ims={paras[i].ims} list={paras[i].list ?? "-"}");
        }
    }

    /// <summary>自测用：把 FlowDocument 渲染成 PNG 并统计格式数量（--markdown-doc-test）</summary>
    private static void RenderDocReport(System.Windows.Documents.FlowDocument doc, string file,
        System.Text.StringBuilder report, string tag)
    {
        doc.FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
        doc.FontSize = 13.5;
        doc.LineHeight = 23;
        doc.PageWidth = 420;
        doc.PagePadding = new System.Windows.Thickness(0);

        var viewer = new System.Windows.Controls.FlowDocumentScrollViewer
        {
            Document = doc,
            Padding = new System.Windows.Thickness(16),
            Background = System.Windows.Media.Brushes.White,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
        };
        const double width = 452;
        viewer.Measure(new System.Windows.Size(width, 4000));
        var h = Math.Min(4000, Math.Max(120, viewer.DesiredSize.Height));
        viewer.Arrange(new System.Windows.Rect(0, 0, width, h));
        viewer.UpdateLayout();

        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(width * 2), (int)(h * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(viewer);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var fs = File.Create(Path.Combine(Directory.GetCurrentDirectory(), file))) encoder.Save(fs);

        int bold = 0, italic = 0, under = 0, strike = 0, lists = 0, links = 0, images = 0;
        void WalkInlines(System.Windows.Documents.InlineCollection inlines)
        {
            foreach (var inl in inlines)
            {
                switch (inl)
                {
                    case System.Windows.Documents.Bold b: bold++; WalkInlines(b.Inlines); break;
                    case System.Windows.Documents.Italic it: italic++; WalkInlines(it.Inlines); break;
                    case System.Windows.Documents.Underline u: under++; WalkInlines(u.Inlines); break;
                    case System.Windows.Documents.Hyperlink: links++; break;
                    case System.Windows.Documents.Span s:
                        if (s.TextDecorations == System.Windows.TextDecorations.Strikethrough) strike++;
                        WalkInlines(s.Inlines);
                        break;
                    case System.Windows.Documents.InlineUIContainer: images++; break;
                }
            }
        }
        void WalkBlocks(System.Windows.Documents.BlockCollection blocks)
        {
            foreach (var blk in blocks)
            {
                switch (blk)
                {
                    case System.Windows.Documents.List list:
                        lists++;
                        foreach (var item in list.ListItems) WalkBlocks(item.Blocks);
                        break;
                    case System.Windows.Documents.Paragraph p: WalkInlines(p.Inlines); break;
                }
            }
        }
        WalkBlocks(doc.Blocks);
        report.AppendLine($"[{tag}] {file} 高={h:F0} 段落/列表: 列表{lists} 粗{bold} 斜{italic} 下划{under} 删除{strike} 链接{links} 图{images}");
    }

    public static void Log(string message)
    {
        try
        {
            // 日志超过 5MB 就只保留尾部 1MB：以前日志能涨到几百 MB，写入越来越慢，界面会跟着卡。
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > LogMaxBytes)
            {
                var keep = 1024 * 1024;
                using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var start = Math.Max(0, info.Length - keep);
                fs.Seek(start, SeekOrigin.Begin);
                var buf = new byte[info.Length - start];
                var read = fs.Read(buf, 0, buf.Length);
                var tail = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                var cut = tail.IndexOf('\n');
                if (cut >= 0) tail = tail[(cut + 1)..];
                File.WriteAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} （旧日志已截断，仅保留最近部分）\n{tail}");
            }
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}\n");
        }
        catch { /* 日志失败不影响运行 */ }
    }

    private System.Threading.Mutex? _instanceMutex;

    /// <summary>格式高亮自测：构造编辑器、选中加粗词、反射调用 UpdateToolbarState，输出各按钮激活态</summary>
    private static void RunStateTest()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var store = new CardStore();
            var editor = new Views.RichCardEditor(store, null);
            var para = new System.Windows.Documents.Paragraph();
            para.Inlines.Add(new System.Windows.Documents.Run("普通 "));
            var boldRun = new System.Windows.Documents.Run("加粗词") { FontWeight = FontWeights.Bold };
            para.Inlines.Add(boldRun);
            var plainRun = new System.Windows.Documents.Run("普通词");
            para.Inlines.Add(plainRun);
            editor.EditorBox.Document.Blocks.Add(para);

            var t = typeof(Views.RichCardEditor);
            var miState = t.GetMethod("UpdateToolbarState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var miDeco = t.GetMethod("ToggleDecoration", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var miQuote = t.GetMethod("Quote_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            void Refresh() => miState.Invoke(editor, null);
            // 格式切换会合并/拆分 Inline，按文本末尾偏移重新选中「普通词」（段末3字符）
            void SelectPlain()
            {
                var p = editor.EditorBox.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().First();
                var end = p.ContentEnd;
                var start = end.GetPositionAtOffset(-3) ?? p.ContentStart;
                editor.EditorBox.Selection.Select(start, end);
            }
            void Deco(TextDecorationLocation loc) => miDeco.Invoke(editor, new object[] { loc });
            string DecoState()
            {
                var d = editor.EditorBox.Selection.GetPropertyValue(System.Windows.Documents.Inline.TextDecorationsProperty)
                    as TextDecorationCollection;
                return d == null ? "无" : string.Join(",", d.Select(x => x.Location.ToString()));
            }

            var miWeight = t.GetMethod("ToggleWeight", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var miStyle = t.GetMethod("ToggleStyle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            void SelectWholePara()
            {
                var p = editor.EditorBox.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().First();
                editor.EditorBox.Selection.Select(p.ContentStart, p.ContentEnd);
            }

            // 1 粗体：全加粗选区直接取消
            editor.EditorBox.Selection.Select(boldRun.ContentStart, boldRun.ContentEnd);
            Refresh();
            sb.AppendLine($"[粗体] 选中加粗词 Bold={editor.BoldBtn.Tag ?? "off"}（期望 Active）");
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[粗体] 取消后 Bold={editor.BoldBtn.Tag ?? "off"}（期望 off）");
            // 2 粗体：混合选区（普通+加粗）第一次统一加粗、第二次全部取消
            SelectWholePara();
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[粗体-混合] 第一次 Bold={editor.BoldBtn.Tag ?? "off"}（期望 Active，全段统一加粗）");
            SelectWholePara();
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[粗体-混合] 第二次 Bold={editor.BoldBtn.Tag ?? "off"}（期望 off，全段取消）");

            // 3 斜体开/关（自实现）
            SelectPlain();
            miStyle.Invoke(editor, null);
            sb.AppendLine($"[斜体] 开启 Italic={editor.ItalicBtn.Tag ?? "off"}（期望 Active）");
            SelectPlain();
            miStyle.Invoke(editor, null);
            sb.AppendLine($"[斜体] 取消 Italic={editor.ItalicBtn.Tag ?? "off"}（期望 off）");

            // 3 下划线开/关
            SelectPlain();
            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[下划线] 开启 U={editor.UnderlineBtn.Tag ?? "off"} 装饰={DecoState()}（期望 Active/Underline）");
            SelectPlain();
            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[下划线] 取消 U={editor.UnderlineBtn.Tag ?? "off"} 装饰={DecoState()}（期望 off/无）");

            // 4 删除线开/关
            SelectPlain();
            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[删除线] 开启 S={editor.StrikeBtn.Tag ?? "off"} 装饰={DecoState()}（期望 Active/Strikethrough）");
            SelectPlain();
            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[删除线] 取消 S={editor.StrikeBtn.Tag ?? "off"} 装饰={DecoState()}（期望 off/无）");

            // 5 下划线+删除线共存，再单独取消下划线
            SelectPlain();
            Deco(TextDecorationLocation.Underline);
            SelectPlain();
            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[共存] 两者开启 U={editor.UnderlineBtn.Tag ?? "off"} S={editor.StrikeBtn.Tag ?? "off"} 装饰={DecoState()}");
            SelectPlain();
            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[共存] 仅取消下划线 U={editor.UnderlineBtn.Tag ?? "off"} S={editor.StrikeBtn.Tag ?? "off"} 装饰={DecoState()}（期望 off/Active/Strikethrough）");
            SelectPlain();
            Deco(TextDecorationLocation.Strikethrough); // 清理

            // 6 代码块：改为独立编辑框，插入逻辑在下面「代码块插入」用例里单独验证

            // 7 引用开/关
            SelectPlain();
            miQuote.Invoke(editor, new object?[] { null, null });
            Refresh();
            sb.AppendLine($"[引用] 开启 Quote={editor.QuoteBtn.Tag ?? "off"}（期望 Active）");
            SelectPlain();
            miQuote.Invoke(editor, new object?[] { null, null });
            Refresh();
            sb.AppendLine($"[引用] 取消 Quote={editor.QuoteBtn.Tag ?? "off"}（期望 off）");

            // 8 列表开/关
            editor.EditorBox.Selection.Select(editor.EditorBox.Document.ContentEnd, editor.EditorBox.Document.ContentEnd);
            global::System.Windows.Documents.EditingCommands.ToggleNumbering.Execute(null, editor.EditorBox);
            Refresh();
            sb.AppendLine($"[有序] 开启 Ol={editor.OlBtn.Tag ?? "off"} Ul={editor.UlBtn.Tag ?? "off"}（期望 Active/off）");
            global::System.Windows.Documents.EditingCommands.ToggleNumbering.Execute(null, editor.EditorBox);
            Refresh();
            sb.AppendLine($"[有序] 取消 Ol={editor.OlBtn.Tag ?? "off"}（期望 off）");
            global::System.Windows.Documents.EditingCommands.ToggleBullets.Execute(null, editor.EditorBox);
            Refresh();
            sb.AppendLine($"[无序] 开启 Ul={editor.UlBtn.Tag ?? "off"} Ol={editor.OlBtn.Tag ?? "off"}（期望 Active/off）");
            global::System.Windows.Documents.EditingCommands.ToggleBullets.Execute(null, editor.EditorBox);
            Refresh();
            sb.AppendLine($"[无序] 取消 Ul={editor.UlBtn.Tag ?? "off"}（期望 off）");

            // 9 空选区输入态：只移动光标不选文字，切换应立即反映到插入点属性
            void CaretEnd()
            {
                var c = editor.EditorBox.Document.ContentEnd;
                editor.EditorBox.Selection.Select(c, c);
            }
            string WeightNow() => (editor.EditorBox.Selection.GetPropertyValue(System.Windows.Documents.TextElement.FontWeightProperty)
                is FontWeight fw ? fw.ToString() : "Unset");
            CaretEnd();
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[输入态-粗体] 光标处开启 插入点字重={WeightNow()} Bold={editor.BoldBtn.Tag ?? "off"}（期望 Bold/Active）");
            CaretEnd();
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[输入态-粗体] 再次点击关闭 插入点字重={WeightNow()} Bold={editor.BoldBtn.Tag ?? "off"}（期望 Normal/off）");
            CaretEnd();
            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[输入态-下划线] 开启 装饰={DecoState()} U={editor.UnderlineBtn.Tag ?? "off"}（期望 Underline/Active）");
            CaretEnd();
            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[输入态-下划线] 关闭 装饰={DecoState()} U={editor.UnderlineBtn.Tag ?? "off"}（期望 无/off）");
            CaretEnd();
            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[输入态-删除线] 开启 装饰={DecoState()} S={editor.StrikeBtn.Tag ?? "off"}（期望 Strikethrough/Active）");
            CaretEnd();
            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[输入态-删除线] 关闭 装饰={DecoState()} S={editor.StrikeBtn.Tag ?? "off"}（期望 无/off）");

            // 9b 插入点文本写入：验证开启/关闭后的第一个字符，而不是只检查按钮 Tag
            var inputPara = new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(""));
            editor.EditorBox.Document.Blocks.Add(inputPara);
            editor.Show();
            editor.Activate();
            editor.EditorBox.Focus();
            void CaretInputEnd()
            {
                var c = inputPara.ContentEnd;
                editor.EditorBox.Selection.Select(c, c);
                editor.EditorBox.Focus();
            }
            void TypeInput(string text)
            {
                // 真实链路：先 PreviewTextInput（未处理则交给编辑器的 TextInput 原生插入，格式由 TextChanged 后补）
                var composition = new System.Windows.Input.TextComposition(
                    System.Windows.Input.InputManager.Current, editor.EditorBox, text);
                var args = new System.Windows.Input.TextCompositionEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice, composition)
                {
                    RoutedEvent = System.Windows.UIElement.PreviewTextInputEvent
                };
                editor.EditorBox.RaiseEvent(args);
                if (args.Handled) return;
                var input = new System.Windows.Input.TextCompositionEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    new System.Windows.Input.TextComposition(
                        System.Windows.Input.InputManager.Current, editor.EditorBox, text))
                {
                    RoutedEvent = System.Windows.UIElement.TextInputEvent
                };
                editor.EditorBox.RaiseEvent(input);
                editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            }
            System.Windows.Documents.Run? TypedRun(string text) => inputPara.Inlines
                .OfType<System.Windows.Documents.Run>().LastOrDefault(r => r.Text.Contains(text));
            string TypedWeight(string text) => TypedRun(text)?.FontWeight.ToString() ?? "Missing";
            string TypedStyle(string text) => TypedRun(text)?.FontStyle.ToString() ?? "Missing";
            string TypedDeco(string text) => TypedRun(text)?.TextDecorations == null
                ? "无"
                : string.Join(",", TypedRun(text)!.TextDecorations.Select(d => d.Location.ToString()));

            CaretInputEnd();
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[首字-粗体] 点击后立即 Bold={editor.BoldBtn.Tag ?? "off"}（期望 Active）");
            TypeInput("B");
            sb.AppendLine($"[首字-粗体] 第一字 B 字重={TypedWeight("B")}（期望 Bold）");
            miWeight.Invoke(editor, null);
            sb.AppendLine($"[首字-粗体] 再点后立即 Bold={editor.BoldBtn.Tag ?? "off"}（期望 off）");
            TypeInput("N");
            sb.AppendLine($"[首字-粗体] 关闭后第一字 N 字重={TypedWeight("N")}（期望 Normal）");

            miStyle.Invoke(editor, null);
            sb.AppendLine($"[首字-斜体] 点击后立即 Italic={editor.ItalicBtn.Tag ?? "off"}（期望 Active）");
            TypeInput("I");
            sb.AppendLine($"[首字-斜体] 第一字 I 样式={TypedStyle("I")}（期望 Italic）");
            miStyle.Invoke(editor, null);
            TypeInput("i");
            sb.AppendLine($"[首字-斜体] 关闭后第一字 i 样式={TypedStyle("i")} Italic={editor.ItalicBtn.Tag ?? "off"}（期望 Normal/off）");

            Deco(TextDecorationLocation.Underline);
            sb.AppendLine($"[首字-下划线] 点击后立即 U={editor.UnderlineBtn.Tag ?? "off"}（期望 Active）");
            TypeInput("U");
            sb.AppendLine($"[首字-下划线] 第一字 U 装饰={TypedDeco("U")}（期望 Underline）");
            Deco(TextDecorationLocation.Underline);
            TypeInput("u");
            sb.AppendLine($"[首字-下划线] 关闭后第一字 u 装饰={TypedDeco("u")} U={editor.UnderlineBtn.Tag ?? "off"}（期望 无/off）");

            Deco(TextDecorationLocation.Strikethrough);
            sb.AppendLine($"[首字-删除线] 点击后立即 S={editor.StrikeBtn.Tag ?? "off"}（期望 Active）");
            TypeInput("S");
            sb.AppendLine($"[首字-删除线] 第一字 S 装饰={TypedDeco("S")}（期望 Strikethrough）");
            Deco(TextDecorationLocation.Strikethrough);
            TypeInput("s");
            sb.AppendLine($"[首字-删除线] 关闭后第一字 s 装饰={TypedDeco("s")} S={editor.StrikeBtn.Tag ?? "off"}（期望 无/off）");
            var insertedText = new System.Windows.Documents.TextRange(inputPara.ContentStart, inputPara.ContentEnd).Text.TrimEnd('\r', '\n');
            // TypedDeco 在无装饰时可能返回 "无" 或空串，两种都算没有装饰
            static bool NoDeco(string s) => string.IsNullOrEmpty(s) || s == "无";
            var firstInputPass = insertedText == "BNIiUuSs"
                                 && TypedWeight("B") == "Bold" && TypedWeight("N") == "Normal"
                                 && TypedStyle("I") == "Italic" && TypedStyle("i") == "Normal"
                                 && TypedDeco("U") == "Underline" && NoDeco(TypedDeco("u"))
                                 && TypedDeco("S") == "Strikethrough" && NoDeco(TypedDeco("s"));
            sb.AppendLine($"[首字-完整文本] {insertedText}（期望 BNIiUuSs，无重复、无丢失）");
            sb.AppendLine(firstInputPass ? "FIRST-INPUT-TEST-PASS" : "FIRST-INPUT-TEST-FAIL");
            if (!firstInputPass) throw new InvalidOperationException("首字符格式或插入文本校验失败");
            sb.AppendLine($"[首字-焦点] 工具按钮 Focusable={editor.BoldBtn.Focusable}/{editor.ItalicBtn.Focusable}/{editor.UnderlineBtn.Focusable}/{editor.StrikeBtn.Focusable}（期望全部 False）");

            // 10 链接插入：直接在文档末尾插入（原有用例）
            CaretEnd();
            var link = editor.InsertLinkCore("吃饭", "https://baidu.com");
            var linkText = new System.Windows.Documents.TextRange(link.ContentStart, link.ContentEnd).Text;
            var paraLinks = editor.EditorBox.Document.Blocks.OfType<System.Windows.Documents.Paragraph>()
                .SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Hyperlink>()).ToList();
            sb.AppendLine($"[链接] 插入成功 文本={linkText} 地址={link.NavigateUri} 颜色={(link.Foreground as System.Windows.Media.SolidColorBrush)?.Color} 文档内链接数={paraLinks.Count}（期望 吃饭/https://baidu.com/FF0563C1/1）");

            // 10b 复现 v1.1.5 旧算法：在已有文字的段落里插入，再按偏移反推起点
            foreach (var (where, pick) in new (string, Func<System.Windows.Documents.FlowDocument, System.Windows.Documents.TextPointer>)[]
                     {
                         ("行尾（段落内容末尾）", d => ((System.Windows.Documents.Paragraph)d.Blocks.FirstBlock).ContentEnd.GetPositionAtOffset(-1)!),
                         ("行首（第二段开头）", d => ((System.Windows.Documents.Paragraph)d.Blocks.LastBlock).ContentStart),
                         ("文档末尾", d => d.ContentEnd)
                     })
            {
                var doc = new System.Windows.Documents.FlowDocument(
                    new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("同一行文本内容")));
                doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第二段")));
                var repro = new System.Windows.Controls.RichTextBox { Document = doc };
                try
                {
                    repro.Selection.Select(pick(doc), pick(doc));
                    var c = repro.CaretPosition;
                    c.InsertTextInRun("旧法");
                    var oldStart = c.GetPositionAtOffset(-2) ?? c;
                    _ = new System.Windows.Documents.Hyperlink(oldStart, c);
                    sb.AppendLine($"[链接-旧算法] {where}：未报错");
                }
                catch (Exception ex) { sb.AppendLine($"[链接-旧算法] {where}：报错 {ex.Message}"); }
            }

            // 10c 新算法四个场景：行中有文本、行中光标、行首、跨段落选区
            (bool ok, string detail) TryLink(Action position, string text)
            {
                var doc = new System.Windows.Documents.FlowDocument(
                    new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("同一行文本内容")));
                doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第二段文字")));
                editor.EditorBox.Document = doc;
                try
                {
                    position();
                    editor.InsertLinkCore(text, "https://example.com/" + Uri.EscapeDataString(text));
                    var p1 = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    var p2 = (System.Windows.Documents.Paragraph)doc.Blocks.LastBlock;
                    var t1 = new System.Windows.Documents.TextRange(p1.ContentStart, p1.ContentEnd).Text.TrimEnd('\r', '\n');
                    var t2 = new System.Windows.Documents.TextRange(p2.ContentStart, p2.ContentEnd).Text.TrimEnd('\r', '\n');
                    var count = doc.Blocks.OfType<System.Windows.Documents.Paragraph>()
                        .SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Count();
                    return (count >= 1 && (t1 + t2).Contains(text), $"第一段={t1} 第二段={t2} 链接数={count}");
                }
                catch (Exception ex) { return (false, "异常：" + ex.Message); }
            }
            void CaretInPara(int index, int backFromEnd)
            {
                var doc = (System.Windows.Documents.FlowDocument)editor.EditorBox.Document;
                var p = (System.Windows.Documents.Paragraph)doc.Blocks.ElementAt(index);
                var c = p.ContentEnd.GetPositionAtOffset(-backFromEnd) ?? p.ContentStart;
                editor.EditorBox.Selection.Select(c, c);
            }

            var sc1 = TryLink(() => CaretInPara(0, 1), "行尾链接");
            sb.AppendLine($"[链接-行尾] {(sc1.ok ? "PASS" : "FAIL")} {sc1.detail}");
            var sc2 = TryLink(() => CaretInPara(0, 3), "行中链接");
            sb.AppendLine($"[链接-行中] {(sc2.ok ? "PASS" : "FAIL")} {sc2.detail}（期望内嵌在文字中间）");
            var sc3 = TryLink(() =>
            {
                var doc = (System.Windows.Documents.FlowDocument)editor.EditorBox.Document;
                var p2 = (System.Windows.Documents.Paragraph)doc.Blocks.LastBlock;
                editor.EditorBox.Selection.Select(p2.ContentStart, p2.ContentStart);
            }, "行首链接");
            sb.AppendLine($"[链接-行首] {(sc3.ok ? "PASS" : "FAIL")} {sc3.detail}（期望第二段=行首链接第二段文字）");
            var sc4 = TryLink(() =>
            {
                var doc = (System.Windows.Documents.FlowDocument)editor.EditorBox.Document;
                var p1 = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                var p2 = (System.Windows.Documents.Paragraph)doc.Blocks.LastBlock;
                editor.EditorBox.Selection.Select(p1.ContentStart, p2.ContentEnd);
            }, "跨段链接");
            sb.AppendLine($"[链接-跨段选区] {(sc4.ok ? "PASS" : "FAIL")} {sc4.detail}");
            var sc5 = TryLink(() =>
            {
                var doc = (System.Windows.Documents.FlowDocument)editor.EditorBox.Document;
                var p1 = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                editor.EditorBox.Selection.Select(p1.ContentStart, p1.ContentEnd.GetPositionAtOffset(-1));
            }, "同一行文本内容");
            sb.AppendLine($"[链接-选中原文] {(sc5.ok ? "PASS" : "FAIL")} {sc5.detail}（期望原文不变并套上链接）");
            var linkPass = sc1.ok && sc2.ok && sc3.ok && sc4.ok && sc5.ok;
            sb.AppendLine(linkPass ? "LINK-TEST-PASS" : "LINK-TEST-FAIL");
            if (!linkPass) throw new InvalidOperationException("链接插入场景校验失败");

            // 11 代码块插入：独立编辑框写入的同一入口，验证灰底等宽、换行、序列化与 HTML
            var codeDoc = new System.Windows.Documents.FlowDocument(
                new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
            editor.EditorBox.Document = codeDoc;
            var emptyPara = (System.Windows.Documents.Paragraph)codeDoc.Blocks.FirstBlock;
            editor.EditorBox.Selection.Select(emptyPara.ContentStart, emptyPara.ContentStart);
            var codePara = editor.InsertCodeBlockCore("Get-Date\nWrite-Host 'ok'", "PowerShell");
            var codeText = new System.Windows.Documents.TextRange(codePara.ContentStart, codePara.ContentEnd).Text;
            var codeOk = codePara.FontFamily.Source.Contains("Consolas")
                         && codePara.Background is System.Windows.Media.SolidColorBrush
                         && codePara.Inlines.OfType<System.Windows.Documents.LineBreak>().Count() == 1
                         && codeText.Contains("Get-Date") && codeText.Contains("Write-Host 'ok'")
                         && codeDoc.Blocks.Count == 3;
            sb.AppendLine($"[代码块] 字体={codePara.FontFamily} 底色={(codePara.Background as System.Windows.Media.SolidColorBrush)?.Color} 段数={codeDoc.Blocks.Count} 文本={codeText.Replace("\r\n", "⏎").Replace("\n", "⏎")}（期望 Consolas/#FFF7F8FA/3）");
            var roundTrip = Services.RichTextConverter.Deserialize(Services.RichTextConverter.Serialize(codeDoc));
            var rtPara = roundTrip?.Blocks.OfType<System.Windows.Documents.Paragraph>()
                .FirstOrDefault(p => p.FontFamily.Source.Contains("Consolas"));
            var rtText = rtPara == null ? "(缺)" : new System.Windows.Documents.TextRange(rtPara.ContentStart, rtPara.ContentEnd).Text;
            var rtHtml = roundTrip == null ? "" : Services.HtmlConverter.ToHtmlFragment(roundTrip);
            var codeRoundOk = rtPara != null && rtText.Contains("Get-Date") && rtHtml.Contains("<pre");
            sb.AppendLine($"[代码块-往返] 富文本={rtText.Replace("\r\n", "⏎").Replace("\n", "⏎")} HTML含pre={rtHtml.Contains("<pre")}（期望保留两行文本与 pre）");
            sb.AppendLine(codeOk && codeRoundOk ? "CODE-BLOCK-TEST-PASS" : "CODE-BLOCK-TEST-FAIL");
            if (!codeOk || !codeRoundOk) throw new InvalidOperationException("代码块插入校验失败");
            editor.Close();

            sb.AppendLine("STATE-TEST-DONE");
        }
        catch (Exception ex) { sb.AppendLine("ERROR: " + ex); }
        File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ChatSnippet", "state_test.txt"), sb.ToString());
        Current.Shutdown();
    }

    /// <summary>
    /// 扫码登录（免自建应用）自测：WebView2 运行时可用性、租户域名归一化、
    /// Cookie 头拼装与去重、登录态识别规则。
    /// </summary>

    /// <summary>
    /// 搜索性能自测：造 N 张卡片到临时库，量「每次按键刷新」的耗时、实际生成的列表项与内存。
    /// 用法：ChatSnippet.exe --search-bench [卡片数]
    /// </summary>
    private static async Task RunSearchBenchAsync(MainWindow mw, int cardCount)
    {
        var sb = new System.Text.StringBuilder();
        var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_SearchBench");
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "bench_cards.db");
        try
        {
            if (File.Exists(db)) File.Delete(db);
            var bench = new CardStore(db, seedIfEmpty: false);

            var bodies = new[]
            {
                "飞书服务台知识库导出的答案里图片是私链，直接用程序请求会返回 401 身份认证失败，需要在请求头里带上登录 Cookie。",
                "导入 Excel 时如果某一行图片下载失败，整行不再被丢弃，图片位置替换为占位文字，并在预览窗的警告区列出待补链接。",
                "标准问答的标题与分类要保持一致，重复导入按固定编号匹配，没有编号时按分类路径加标题兜底。",
                "常用回复模板：收到，我们先核对一下，稍后给你结论。需要补充材料的话我会直接在这里列清单。",
                "命令示例：dotnet publish ChatSnippet.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true"
            };

            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using var tx = conn.BeginTransaction();
                for (var i = 0; i < cardCount; i++)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key)
                        VALUES($t,$c1,$c2,$c3,$k,$b,$f,$u,'',$pt,'',$o,'')
                        """;
                    var body = bodies[i % bodies.Length] + "（第 " + i + " 条）";
                    var blocks = "[{\"Type\":\"text\",\"Content\":" + System.Text.Json.JsonSerializer.Serialize(body) + "}]";
                    cmd.Parameters.AddWithValue("$t", $"知识库问答 {i}：{bodies[i % bodies.Length][..12]}");
                    cmd.Parameters.AddWithValue("$c1", i % 3 == 0 ? "知识库" : "日常");
                    cmd.Parameters.AddWithValue("$c2", i % 3 == 0 ? "标准问答" : "回复模板");
                    cmd.Parameters.AddWithValue("$c3", "");
                    cmd.Parameters.AddWithValue("$k", "导入\n认证\n图片\n模板");
                    cmd.Parameters.AddWithValue("$b", blocks);
                    cmd.Parameters.AddWithValue("$f", i % 11 == 0 ? 1L : 0L);
                    cmd.Parameters.AddWithValue("$u", DateTime.Now.AddMinutes(-i).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$pt", body);
                    cmd.Parameters.AddWithValue("$o", i % 9 == 0 ? "错误码 401 Unauthorized" : "");
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }

            bench.Reload();
            sb.AppendLine($"卡片数={bench.Cards.Count}（临时库 {db}）");

            var panel = new Views.SearchPanel(bench) { Left = 80, Top = 60 };
            panel.Show();
            await Task.Delay(600);
            panel.UpdateLayout();

            // 兼容新旧两版：新版有 FlushSearch（去抖立即生效），旧版直接同步刷新
            var flush = typeof(Views.SearchPanel).GetMethod("FlushSearch",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var pageSize = typeof(Views.SearchPanel).GetMethod("BenchPageSize",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

            (double Logic, double Layout, double Search) Measure(string q)
            {
                var swSearch = System.Diagnostics.Stopwatch.StartNew();
                bench.Search(q);
                swSearch.Stop();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                panel.SearchBox.Text = q;
                flush?.Invoke(panel, null);
                sw.Stop();
                var logic = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                panel.UpdateLayout();
                sw.Stop();
                return (logic, sw.Elapsed.TotalMilliseconds, swSearch.Elapsed.TotalMilliseconds);
            }

            void Report(string label, string q)
            {
                var (logic, layout, search) = Measure(q);
                var items = panel.CardsList.Items.Count;
                sb.AppendLine($"  {label} 关键词=「{q}」 搜索={search:F1}ms 刷新={logic:F1}ms 布局={layout:F1}ms 合计={logic + layout:F1}ms 列表项={items}");
            }

            Measure("");
            await Task.Delay(300);

            sb.AppendLine("场景 0：不同每页张数下的布局耗时（关键词留空，命中全部）");
            foreach (var size in new[] { 12, 30, 60, 120 })
            {
                if (pageSize == null) break;
                pageSize.Invoke(panel, new object[] { size });
                var (l1, l2, _) = Measure("");
                sb.AppendLine($"  每页 {size} 张：刷新={l1:F1}ms 布局={l2:F1}ms 列表项={panel.CardsList.Items.Count}");
            }
            if (pageSize != null) pageSize.Invoke(panel, new object[] { 12 });

            sb.AppendLine("场景 1：打开面板全量列表");
            Report("全量", "");

            sb.AppendLine("场景 2：逐字输入「知识库导入认证」");
            var typed = "知识库导入认证";
            var cur = "";
            var times = new List<double>();
            foreach (var ch in typed)
            {
                cur += ch;
                var (l1, l2, s1) = Measure(cur);
                times.Add(l1 + l2);
                sb.AppendLine($"  「{cur}」 搜索={s1:F1} 刷新={l1:F1} 布局={l2:F1} 合计={l1 + l2:F1}ms 列表项={panel.CardsList.Items.Count}");
            }

            sb.AppendLine("场景 3：逐字删除回到空");
            var del = new List<double>();
            while (cur.Length > 0)
            {
                cur = cur[..^1];
                var (l1, l2, _) = Measure(cur);
                del.Add(l1 + l2);
                sb.AppendLine($"  「{cur}」 刷新={l1:F1} 布局={l2:F1} 合计={l1 + l2:F1}ms 列表项={panel.CardsList.Items.Count}");
            }

            var mem = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0;
            sb.AppendLine($"输入平均={times.Average():F1}ms 最大={times.Max():F1}ms｜删除平均={del.Average():F1}ms 最大={del.Max():F1}ms");
            sb.AppendLine($"内存={mem:F0}MB（GC 已回收 {GC.GetTotalMemory(true) / 1048576.0:F0}MB）");
            sb.AppendLine("SEARCH-BENCH-PASS");
        }
        catch (Exception ex)
        {
            sb.AppendLine("SEARCH-BENCH-FAIL\n" + ex);
        }
        finally
        {
            var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "search_bench.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(report)!);
            File.WriteAllText(report, sb.ToString());
            Current.Shutdown();
        }
    }



    /// <summary>
    /// 自测（v1.2.17）：搜索分页与增量同步的正确性——首屏只铺一页、滚动能续页、
    /// 列表顺序与搜索结果一致、切关键词后不重复不残留。输出 search_page_test.txt
    /// </summary>
    private static async Task RunSearchPageTestAsync(MainWindow mw)
    {
        var lines = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_SearchPageTest");
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "page_cards.db");
        try
        {
            if (File.Exists(db)) File.Delete(db);
            var store = new CardStore(db, seedIfEmpty: false);
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using var tx = conn.BeginTransaction();
                for (var i = 0; i < 40; i++)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key)
                        VALUES($t,'知识库','标准问答','','导入',  '[{"Type":"text","Content":"正文内容"}],  0, $u,'',$pt,'','','')
                        """;
                    cmd.CommandText = "INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key) " +
                        "VALUES($t,'知识库','标准问答','','导入','[{\"Type\":\"text\",\"Content\":\"正文内容\"}]',0,$u,'',$pt,'','','')";
                    cmd.Parameters.AddWithValue("$t", $"知识库问答 {i}");
                    cmd.Parameters.AddWithValue("$u", DateTime.Now.AddMinutes(-i).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$pt", "正文内容");
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            store.Reload();

            var panel = new Views.SearchPanel(store) { Left = 80, Top = 60 };
            panel.Show();
            await Task.Delay(500);
            panel.UpdateLayout();

            void Check(bool ok, string label)
                => lines.Add((ok ? "PASS " : "FAIL ") + label);

            List<long> WindowSlice(Views.SearchPanel p)
                => p.BenchResultIds().Skip(p.BenchWindowStart).Take(p.BenchShown - p.BenchWindowStart).ToList();

            var page = panel.BenchPageCount;
            Check(page > 0 && page <= 30, $"每页张数= {page}（不超过 30，首屏不铺全部）");

            panel.SearchBox.Text = "";
            panel.FlushSearch();
            panel.UpdateLayout();
            var total = panel.BenchResultIds().Count;
            var shown = panel.BenchShown;
            Check(total == 40, $"全量命中 {total} 张");
            Check(shown == Math.Min(page, total), $"首屏只铺 {shown} 张（应等于每页张数）");
            Check(panel.CardsList.Items.Count == shown, $"列表项数 {panel.CardsList.Items.Count} 与首屏张数一致");

            var viewIds = panel.BenchViewIds();
            var resultIds = panel.BenchResultIds();
            Check(viewIds.SequenceEqual(WindowSlice(panel)), "列表顺序与搜索结果窗口内顺序完全一致");

            panel.BenchExtend();
            panel.UpdateLayout();
            Check(panel.BenchShown == Math.Min(page * 2, total), $"续页后铺到 {panel.BenchShown} 张");
            Check(panel.BenchViewIds().SequenceEqual(WindowSlice(panel)), "续页后顺序仍与搜索结果一致");

            panel.SearchBox.Text = "知识库问答 3";
            panel.FlushSearch();
            panel.UpdateLayout();
            var narrowed = panel.BenchViewIds();
            Check(narrowed.Count > 0 && narrowed.Distinct().Count() == narrowed.Count, $"换关键词后 {narrowed.Count} 张、无重复");
            Check(narrowed.SequenceEqual(WindowSlice(panel)), "换关键词后顺序仍正确");
            Check(panel.BenchShown <= page, $"换关键词后首屏回到 {panel.BenchShown} 张（重新分页）");

            panel.SearchBox.Text = "zzzz不匹配";
            panel.FlushSearch();
            panel.UpdateLayout();
            Check(panel.CardsList.Items.Count == 0 && panel.CardsList.Visibility != Visibility.Visible, "无命中时列表清空并隐藏");

            panel.SearchBox.Text = "";
            panel.FlushSearch();
            panel.UpdateLayout();
            Check(panel.BenchViewIds().SequenceEqual(WindowSlice(panel)), "清空关键词回到全量且顺序正确");
            Check(panel.CardsList.Items.Count == Math.Min(page, 40), "清空后仍只铺一页");

            // 滚到底部应自动续页（真实滚动路径）
            var before = panel.BenchShown;
            panel.ListScroll.ScrollToEnd();
            await Task.Delay(250);
            panel.UpdateLayout();
            Check(panel.BenchShown > before, $"滚到底部自动续页：{before} → {panel.BenchShown} 张");
            Check(panel.BenchViewIds().SequenceEqual(WindowSlice(panel)), "自动续页后顺序仍与搜索结果一致");

            lines.Add("SEARCH-PAGE-TEST-PASS");
        }
        catch (Exception ex)
        {
            lines.Add("SEARCH-PAGE-TEST-FAIL\n" + ex);
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "search_page_test.txt"), lines); }
            catch (Exception ex) { Log("写 search_page_test 失败: " + ex.Message); }
            Current.Shutdown();
        }
    }

    /// <summary>
    /// v1.2.18 窗口回收自测：几百张结果一直往下滚，实现中的卡片张数必须停在封顶值、
    /// 顺序不能乱；滚回顶部能按整行补回，不重复不丢卡。
    /// </summary>
    private static async Task RunSearchWindowTestAsync(MainWindow mw)
    {
        var lines = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_SearchWindowTest");
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "window_cards.db");
        try
        {
            if (File.Exists(db)) File.Delete(db);
            var store = new CardStore(db, seedIfEmpty: false);
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using var tx = conn.BeginTransaction();
                for (var i = 0; i < 200; i++)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key) " +
                        "VALUES($t,'知识库','标准问答','','导入','[{\"Type\":\"text\",\"Content\":\"正文内容\"}]',0,$u,'',$pt,'','','')";
                    cmd.Parameters.AddWithValue("$t", $"知识库问答 {i}");
                    cmd.Parameters.AddWithValue("$u", DateTime.Now.AddMinutes(-i).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$pt", "正文内容");
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            store.Reload();

            var panel = new Views.SearchPanel(store) { Left = 80, Top = 60 };
            panel.Show();
            await Task.Delay(500);
            panel.UpdateLayout();

            void Check(bool ok, string label) => lines.Add((ok ? "PASS " : "FAIL ") + label);
            List<long> Slice()
                => panel.BenchResultIds().Skip(panel.BenchWindowStart).Take(panel.BenchShown - panel.BenchWindowStart).ToList();

            panel.SearchBox.Text = "";
            panel.FlushSearch();
            panel.UpdateLayout();

            var page = panel.BenchPageCount;
            var cap = panel.BenchWinCap;
            var total = panel.BenchResultIds().Count;
            Check(total == 200, $"合成 200 张，命中 {total} 张");
            Check(panel.BenchRealized == Math.Min(page, total), $"首屏实现 {panel.BenchRealized} 张");
            Check(panel.BenchViewIds().SequenceEqual(Slice()), "首屏顺序与搜索结果一致");

            // 一直往下滚 20 页：窗口必须封顶，顺序必须连续
            for (var i = 0; i < 20; i++) panel.BenchScrollBottom();
            panel.UpdateLayout();
            Check(panel.BenchRealized <= cap, $"滚 20 页后实现张数 {panel.BenchRealized} ≤ 上限 {cap}");
            Check(panel.CardsList.Items.Count == panel.BenchRealized, $"列表项数 {panel.CardsList.Items.Count} 等于实现张数");
            Check(panel.BenchViewIds().SequenceEqual(Slice()), "滚动后窗口顺序仍与搜索结果一致");
            Check(panel.BenchViewIds().Distinct().Count() == panel.BenchViewIds().Count, "窗口内没有重复卡片");
            Check(panel.BenchWindowStart > 0, $"窗口已从顶部回收：起点 {panel.BenchWindowStart}");
            Check(panel.BenchShown > page, $"确实滚到了后面：已加载到第 {panel.BenchShown} 张");

            // 滚回顶部 6 次：应能补回前面，且仍封顶
            var deepStart = panel.BenchWindowStart;
            for (var i = 0; i < 6; i++) panel.BenchScrollTop();
            panel.UpdateLayout();
            Check(panel.BenchWindowStart < deepStart, $"向上滚能补回：起点 {deepStart} → {panel.BenchWindowStart}");
            Check(panel.BenchRealized <= cap, $"补回后实现张数 {panel.BenchRealized} ≤ 上限 {cap}");
            Check(panel.BenchViewIds().SequenceEqual(Slice()), "补回后窗口顺序仍与搜索结果一致");
            Check(panel.BenchViewIds().Distinct().Count() == panel.BenchViewIds().Count, "补回后没有重复卡片");

            // 再往下滚：窗口继续前进且不重复
            var midStart = panel.BenchWindowStart;
            for (var i = 0; i < 8; i++) panel.BenchScrollBottom();
            panel.UpdateLayout();
            Check(panel.BenchWindowStart >= midStart, "再次下滑窗口继续前进");
            Check(panel.BenchViewIds().SequenceEqual(Slice()), "再次下滑窗口顺序仍正确");
            Check(panel.BenchRealized <= cap, $"再次下滑实现张数 {panel.BenchRealized} ≤ 上限 {cap}");

            lines.Add("SEARCH-WINDOW-TEST-PASS");
        }
        catch (Exception ex)
        {
            lines.Add("SEARCH-WINDOW-TEST-FAIL\n" + ex);
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "search_window_test.txt"), lines); }
            catch (Exception ex) { Log("写 search_window_test 失败: " + ex.Message); }
            Current.Shutdown();
        }
    }

    /// <summary>
    /// v1.2.19 星标自测：点一次星标必须立刻变成实心金色、库里真的写成 1，卡片实例不能被换掉（换掉就意味着整库重载）；
    /// 再点一次回到空心；收藏之后切「全部/文本/富文本」不能因为缓存重建而明显变慢。
    /// </summary>
    private static async Task RunFavTestAsync(MainWindow mw)
    {
        var lines = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_FavTest");
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "fav_cards.db");
        try
        {
            if (File.Exists(db)) File.Delete(db);
            var store = new CardStore(db, seedIfEmpty: false);
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using var tx = conn.BeginTransaction();
                for (var i = 0; i < 120; i++)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO cards(title,cat1,cat2,cat3,keywords,blocks,favorite,updated_at,rich_xaml,plain_text,source_id,ocr_text,ocr_key) " +
                        "VALUES($t,'知识库','标准问答','','导入','[{\"Type\":\"text\",\"Content\":\"正文内容\"}]',0,$u,'',$pt,'','','')";
                    cmd.Parameters.AddWithValue("$t", $"知识库问答 {i}");
                    cmd.Parameters.AddWithValue("$u", DateTime.Now.AddMinutes(-i).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$pt", "正文内容");
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            store.Reload();

            var panel = new Views.SearchPanel(store) { Left = 80, Top = 60 };
            panel.Show();
            await Task.Delay(500);
            panel.UpdateLayout();

            void Check(bool ok, string label) => lines.Add((ok ? "PASS " : "FAIL ") + label);

            panel.SearchBox.Text = "";
            panel.FlushSearch();
            panel.UpdateLayout();
            var stateBefore = panel.DemoListState();
            lines.Add("INFO 点星标前：" + stateBefore);

            // 第一次点：收藏
            var r1 = panel.DemoStarClick(0);
            lines.Add("INFO 第一次点星标：" + r1);
            Check(r1.Contains("fav=True"), "第一次点星标后状态为已收藏");
            Check(r1.Contains("glyph=solid"), "星标立刻变成实心（不用重建列表）");
            Check(r1.Contains("fg=#FFE0A030"), "星标立刻变成金色");
            Check(r1.Contains("sameInstance=True"), "卡片实例没被换掉（不再整库重载）");
            Check(r1.Contains("db=True"), "收藏值已写进数据库");

            // 收藏后列表不应被重置
            var stateAfter = panel.DemoListState();
            lines.Add("INFO 点星标后：" + stateAfter);
            Check(stateAfter == stateBefore, "收藏后列表项数与分页位置保持不变（不会被重置到第一页）");

            // 第二次点：取消收藏
            var r2 = panel.DemoStarClick(0);
            lines.Add("INFO 第二次点星标：" + r2);
            Check(r2.Contains("fav=False"), "第二次点星标后状态为未收藏");
            Check(r2.Contains("glyph=hollow"), "星标变回空心");
            Check(r2.Contains("db=False"), "取消收藏已写进数据库");

            // 收藏后切标签页的耗时（以前会因整库重载 + 缓存重建卡一下）
            var sw = System.Diagnostics.Stopwatch.StartNew();
            panel.DemoStarClick(0);
            var tStar = sw.ElapsedMilliseconds;
            sw.Restart();
            panel.DemoTypeFilter("");
            var tAll = sw.ElapsedMilliseconds;
            sw.Restart();
            panel.DemoTypeFilter("text");
            var tText = sw.ElapsedMilliseconds;
            sw.Restart();
            panel.DemoTypeFilter("rich");
            var tRich = sw.ElapsedMilliseconds;
            lines.Add($"INFO 点星标 {tStar}ms｜切全部 {tAll}ms｜切文本 {tText}ms｜切富文本 {tRich}ms（120 张卡，Debug 包）");
            Check(tStar < 300, $"点星标耗时 {tStar}ms < 300ms（只写一列，不再整库重载）");
            Check(tText < 600 && tRich < 600, $"收藏后切标签页 {tText}ms / {tRich}ms 均 < 600ms");

            lines.Add("FAV-TEST-PASS");
        }
        catch (Exception ex)
        {
            lines.Add("FAV-TEST-FAIL\n" + ex);
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "fav_test.txt"), lines); }
            catch (Exception ex) { Log("写 fav_test 失败: " + ex.Message); }
            Current.Shutdown();
        }
    }

    private static void RunWebLoginTest()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var version = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
            sb.AppendLine("WebView2 运行时=" + version);
            if (string.IsNullOrWhiteSpace(version)) throw new InvalidOperationException("本机没有 WebView2 运行时");

            var cases = new (string In, string Out)[]
            {
                ("https://oyb8x9vrsv.feishu.cn/", "oyb8x9vrsv.feishu.cn"),
                ("oyb8x9vrsv.feishu.cn/", "oyb8x9vrsv.feishu.cn"),
                ("oyb8x9vrsv.feishu.cn", "oyb8x9vrsv.feishu.cn"),
                ("", "feishu.cn"),
                ("  https://a.feishu.cn/saipan/v2/x  ", "a.feishu.cn")
            };
            foreach (var (input, expect) in cases)
            {
                var got = Views.WebLoginWindow.NormalizeHost(input);
                sb.AppendLine($"归一化 [{input}] → {got}");
                if (got != expect) throw new InvalidOperationException($"域名归一化不对：{input} → {got}，应为 {expect}");
            }

            var header = Views.WebLoginWindow.BuildCookieHeader(new[]
            {
                ("session", "s1"), ("_csrf_token", "c1"), ("session", "dup"), ("", "empty"), ("passport_web_did", "d1")
            });
            sb.AppendLine("Cookie 头=" + header);
            if (header != "session=s1; _csrf_token=c1; passport_web_did=d1")
                throw new InvalidOperationException("Cookie 头拼装或去重不对");

            var empty = Views.WebLoginWindow.BuildCookieHeader(Array.Empty<(string, string)>());
            if (empty.Length != 0) throw new InvalidOperationException("空 Cookie 列表应拼成空串");

            sb.AppendLine("WEBLOGIN-TEST-PASS");
        }
        catch (Exception ex) { sb.AppendLine("WEBLOGIN-TEST-FAIL\n" + ex); }
        finally
        {
            var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "weblogin_test.txt");
            File.WriteAllText(report, sb.ToString());
            Current.Shutdown();
        }
    }


    /// <summary>
    /// 飞书图片认证自测：Cookie 归一化与域白名单、401 时降级为原链接占位（不丢整行）、
    /// 非飞书域仍能正常下载图片且不带凭证。
    /// </summary>
    private static async Task RunExcelAuthTestAsync(string feishuUrl)
    {
        var sb = new System.Text.StringBuilder();
        var tempDir = Path.Combine(Path.GetTempPath(), "ChatSnippet_ExcelAuthTest_" + Guid.NewGuid().ToString("N"));
        System.Net.HttpListener? listener = null;
        var savedCookie = Services.ExcelImportService.FeishuCookie;
        try
        {
            Directory.CreateDirectory(tempDir);

            // 1) Cookie 归一化
            var norm = Services.ExcelImportService.NormalizeCookie("  Cookie: abc=1; def=2 \r\n");
            sb.AppendLine($"归一化=[{norm}]");
            if (norm != "abc=1; def=2") throw new InvalidOperationException("Cookie 归一化失败");

            // 2) 域白名单
            Services.ExcelImportService.FeishuCookie = "abc=1";
            var feishuAttach = Services.ExcelImportService.WillAttachCookie(feishuUrl);
            var otherAttach = Services.ExcelImportService.WillAttachCookie("https://example.com/a.png");
            sb.AppendLine($"飞书域附带={feishuAttach} 其他域附带={otherAttach}");
            if (!feishuAttach) throw new InvalidOperationException("飞书域没有附带 Cookie");
            if (otherAttach) throw new InvalidOperationException("非飞书域不应附带 Cookie");

            // 3) 本地 HTTP 图片服务：验证普通网络图片仍能下载、且收不到 Cookie
            var port = FreePort();
            var png = MakePng();
            listener = new System.Net.HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            var serverTask = Task.Run(async () =>
            {
                var cookies = new List<string>();
                while (listener.IsListening)
                {
                    System.Net.HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); } catch { break; }
                    cookies.Add(ctx.Request.Headers["Cookie"] ?? "");
                    var buffer = png;
                    ctx.Response.ContentType = "image/png";
                    ctx.Response.ContentLength64 = buffer.Length;
                    await ctx.Response.OutputStream.WriteAsync(buffer);
                    ctx.Response.Close();
                }
                return cookies;
            });

            var localUrl = $"http://127.0.0.1:{port}/ok.png";
            var localFile = Path.Combine(tempDir, "local.xlsx");
            WriteTestWorkbook(localFile, "本地图片", localUrl);
            var localPlan = await Services.ExcelImportService.LoadAsync(localFile, new CardStore(Path.Combine(tempDir, "a.db"), seedIfEmpty: false));
            sb.AppendLine($"本地图片：有效={localPlan.Drafts.Count} 错误={localPlan.Issues.Count} 图片待补={localPlan.Warnings.Count}");
            if (localPlan.Drafts.Count != 1 || localPlan.Issues.Count != 0 || localPlan.Warnings.Count != 0)
                throw new InvalidOperationException("本地 HTTP 图片没有正常内嵌");

            // 4) 飞书私链无凭证：返回 401，降级为原链接占位而不是丢行
            Services.ExcelImportService.FeishuCookie = "";
            var noCookieFile = Path.Combine(tempDir, "feishu-no-cookie.xlsx");
            WriteTestWorkbook(noCookieFile, "飞书图片无凭证", feishuUrl);
            var p1 = await Services.ExcelImportService.LoadAsync(noCookieFile, new CardStore(Path.Combine(tempDir, "b.db"), seedIfEmpty: false));
            sb.AppendLine($"无凭证：有效={p1.Drafts.Count} 错误={p1.Issues.Count} 图片待补={p1.Warnings.Count}｜{p1.Warnings.FirstOrDefault()?.Message}");
            if (p1.Drafts.Count != 1 || p1.Issues.Count != 0 || p1.Warnings.Count != 1)
                throw new InvalidOperationException("401 时应保留整行并记 1 条图片警告");
            var plain1 = Services.RichTextConverter.ToPlainText(Services.RichTextConverter.Deserialize(p1.Drafts[0].Card.RichXaml)!);
            if (!plain1.Contains("图片未能下载") || !plain1.Contains("http")) throw new InvalidOperationException("占位文案没有写入卡片");
            if (!(p1.Warnings[0].Message.Contains("Cookie") || p1.Warnings[0].Message.Contains("认证")))
                throw new InvalidOperationException("401 警告没有提示 Cookie 配置");

            // 5) 飞书私链带（假）凭证：仍 401，提示重新复制
            Services.ExcelImportService.FeishuCookie = "dummy=1";
            var p2 = await Services.ExcelImportService.LoadAsync(noCookieFile, new CardStore(Path.Combine(tempDir, "c.db"), seedIfEmpty: false));
            sb.AppendLine($"假凭证：有效={p2.Drafts.Count} 错误={p2.Issues.Count} 图片待补={p2.Warnings.Count}｜{p2.Warnings.FirstOrDefault()?.Message}");
            if (p2.Drafts.Count != 1 || p2.Warnings.Count != 1) throw new InvalidOperationException("带无效凭证时应同样降级");
            if (!p2.Warnings[0].Message.Contains("过期")) throw new InvalidOperationException("无效凭证没有提示过期");

            listener.Stop();
            var received = await serverTask;
            sb.AppendLine($"本地服务收到 Cookie 次数={received.Count(x => x.Length > 0)}/{received.Count}");
            if (received.Any(x => x.Length > 0)) throw new InvalidOperationException("非飞书域请求不应携带 Cookie");

            sb.AppendLine("EXCEL-AUTH-TEST-PASS");
        }
        catch (Exception ex) { sb.AppendLine("EXCEL-AUTH-TEST-FAIL\n" + ex); }
        finally
        {
            try { listener?.Stop(); } catch { }
            Services.ExcelImportService.FeishuCookie = savedCookie;
            var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "excel_auth_test.txt");
            File.WriteAllText(report, sb.ToString());
            try { Directory.Delete(tempDir, true); } catch { }
            Current.Shutdown();
        }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static byte[] MakePng()
    {
        var w = 8;
        var h = 8;
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 40; pixels[i + 1] = 120; pixels[i + 2] = 220; pixels[i + 3] = 255; }
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
            w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, w * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static void WriteTestWorkbook(string path, string title, string imageUrl)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        var headers = new[] { "1级分类", "2级分类", "3级分类", "问题", "答案", "相似问题", "语言", "卡片ID" };
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        ws.Cell(2, 1).Value = "测试";
        ws.Cell(2, 2).Value = "图片认证";
        ws.Cell(2, 3).Value = "401";
        ws.Cell(2, 4).Value = title;
        ws.Cell(2, 5).Value = System.Text.Json.JsonSerializer.Serialize(new object[]
        {
            new { type = "text", content = "正文照常导入" },
            new { type = "img", src = imageUrl, width = 320, height = 160 }
        });
        ws.Cell(2, 6).Value = "测试";
        ws.Cell(2, 7).Value = "zh";
        ws.Cell(2, 8).Value = "auth-test-001";
        wb.SaveAs(path);
    }

    /// <summary>Excel 导入端到端自测：使用独立临时数据库，验证图片内嵌、重复跳过与更新。</summary>
    /// <summary>自测用：内存里造一张带文字的测试图，自测不再依赖「目录里先有一张截图」</summary>
    private static System.Windows.Media.Imaging.BitmapSource MakeTestImage(int width, int height, string label)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(110, 88, 226)),
                null, new Rect(0, 0, width, height));
            var text = new System.Windows.Media.FormattedText(label,
                System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface("Segoe UI"), Math.Max(10, height / 6.0), System.Windows.Media.Brushes.White, 1.0);
            dc.DrawText(text, new System.Windows.Point(14, Math.Max(4, height / 2.0 - text.Height / 2)));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>自测用：把测试图落成临时 png，给需要文件路径的上传链路用</summary>
    private static string MakeTestImageFile(string name, int width, int height, string label)
    {
        var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-selftest");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(MakeTestImage(width, height, label)));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    /// <summary>自测：Excel 模板导入的卡（富文本 + 内嵌图）走一遍上传，看正文块与图片附件是否都到得了飞书</summary>
    private static async Task RunE2eImportUploadAsync(string excelPath)
    {
        var sb = new System.Text.StringBuilder();
        var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_E2eImport_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
            var plan = await Services.ExcelImportService.LoadAsync(excelPath, store);
            sb.AppendLine($"文件={excelPath}");
            sb.AppendLine($"导入解析：有效={plan.Drafts.Count} 错误={plan.Issues.Count} 图片待补={plan.Warnings.Count} Fatal={plan.FatalError}");
            if (plan.Drafts.Count == 0) throw new InvalidOperationException("模板里没有可导入的行");
            var imported = store.ImportCards(plan.Drafts.Select(d => d.Card).ToList(), updateExisting: false);
            sb.AppendLine($"落库：新增={imported.Inserted}");

            var card = store.Cards.FirstOrDefault(c =>
                           c.SourceId.Contains("image", StringComparison.OrdinalIgnoreCase)
                           || c.Title.Contains("图片")) ?? store.Cards.Last();
            sb.AppendLine($"取到卡片「{card.Title}」富文本长度={card.RichXaml.Length} 块数={card.Blocks.Count} 卡片码={card.Uid}");

            var settings = Services.AppSettings.Load();
            var (ok, msg) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
            sb.AppendLine("上传: " + (ok ? "OK " : "失败 ") + msg);
            sb.AppendLine($"附件={Services.FeishuBitable.LastImageUploaded} 内嵌={Services.FeishuBitable.LastImageInline} 警告={Services.FeishuBitable.LastImageWarning}");
            if (!ok) throw new InvalidOperationException("上传失败：" + msg);

            var (token, _) = await Services.FeishuBitable.EnsureTokenAsync(settings);
            var pendingTable = settings.FeishuBitablePendingTableId.Trim();
            var (rows, err) = await Services.FeishuBitable.ListAsync(settings, token, pendingTable);
            var hit = rows.FirstOrDefault(r => r.Id == card.PendingRecordId);
            if (hit.Id == null || hit.Id.Length == 0) throw new InvalidOperationException("待校验表里没找到刚提交的行：" + err);
            var f = hit.Fields;
            var json = f.TryGetProperty("正文", out var j)
                ? (j.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? string.Concat(j.EnumerateArray().Select(x => x.TryGetProperty("text", out var t) ? t.GetString() : ""))
                    : j.ToString())
                : "";
            var parsed = Services.FeishuCardJson.Parse(json);
            sb.AppendLine("回读块=" + string.Join(" / ", parsed.Blocks.Select(b =>
                b.Type + (string.IsNullOrEmpty(b.Token) ? "" : "(token)"))));
            var attachCount = f.TryGetProperty("图片", out var ims)
                              && ims.ValueKind == System.Text.Json.JsonValueKind.Array ? ims.GetArrayLength() : 0;
            sb.AppendLine($"图片附件={attachCount}");
            var imgBlocks = parsed.Blocks.Count(b => b.Type == "img");
            sb.AppendLine(imgBlocks > 0 && attachCount > 0
                ? "E2E-IMPORT-UPLOAD-PASS"
                : "E2E-IMPORT-UPLOAD-FAIL（正文里没有图块，或附件没上去）");

            var (cok, cerr) = await Services.FeishuBitable.UpdateRecordAsync(
                settings.FeishuBitableAppToken.Trim(), pendingTable, token, card.PendingRecordId, card, "已退回");
            sb.AppendLine("清理(置已退回): " + (cok ? "OK" : cerr));
        }
        catch (Exception ex) { sb.AppendLine("E2E-IMPORT-UPLOAD-FAIL\n" + ex); }
        finally
        {
            File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "e2e_import_upload.txt"), sb.ToString());
            try { Directory.Delete(dir, true); } catch { }
            Current.Shutdown();
        }
    }

    private static async Task RunExcelImportTestAsync(string excelPath)
    {
        var sb = new System.Text.StringBuilder();
        var tempDir = Path.Combine(Path.GetTempPath(), "ChatSnippet_ExcelImportTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var store = new CardStore(Path.Combine(tempDir, "cards.db"), seedIfEmpty: false);
            var plan = await Services.ExcelImportService.LoadAsync(excelPath, store);
            sb.AppendLine($"文件={excelPath}");
            sb.AppendLine($"解析：有效={plan.Drafts.Count} 新增={plan.NewCount} 重复={plan.DuplicateCount} 错误={plan.Issues.Count} 图片待补={plan.Warnings.Count} Fatal={plan.FatalError}");
            foreach (var issue in plan.Issues) sb.AppendLine($"  第{issue.Row}行：{issue.Message}");
            foreach (var warn in plan.Warnings) sb.AppendLine($"  警告 第{warn.Row}行：{warn.Message}");
            if (!string.IsNullOrEmpty(plan.FatalError)) throw new InvalidOperationException(plan.FatalError);
            if (plan.Drafts.Count == 0 || plan.Issues.Count != 0) throw new InvalidOperationException("测试工作簿必须全部通过校验");
            foreach (var draft in plan.Drafts)
            {
                if (string.IsNullOrWhiteSpace(draft.Card.RichXaml)) throw new InvalidOperationException($"第{draft.Row}行没有生成富文本");
                var doc = Services.RichTextConverter.Deserialize(draft.Card.RichXaml)
                          ?? throw new InvalidOperationException($"第{draft.Row}行富文本无法回读");
                if (Services.RichTextConverter.NormalizeFontFamily(doc))
                    throw new InvalidOperationException($"第{draft.Row}行导入字体不是统一的微软雅黑");
                sb.AppendLine($"  第{draft.Row}行：{draft.Card.Title} | SourceId={draft.Card.SourceId} | Xaml={draft.Card.RichXaml.Length} | Text={Services.RichTextConverter.ToPlainText(doc).Length}");
            }

            var first = store.ImportCards(plan.Drafts.Select(d => d.Card).ToList(), updateExisting: false);
            sb.AppendLine($"首次导入：新增={first.Inserted} 更新={first.Updated} 跳过={first.Skipped}");
            if (first.Inserted != plan.Drafts.Count || store.Cards.Count != plan.Drafts.Count)
                throw new InvalidOperationException("首次导入数量不符");
            if (!File.Exists(first.BackupPath)) throw new InvalidOperationException("首次导入备份不存在");

            var secondPlan = await Services.ExcelImportService.LoadAsync(excelPath, store);
            if (secondPlan.DuplicateCount != plan.Drafts.Count)
                throw new InvalidOperationException($"重复匹配失败：{secondPlan.DuplicateCount}/{plan.Drafts.Count}");
            var second = store.ImportCards(secondPlan.Drafts.Select(d => d.Card).ToList(), updateExisting: false);
            sb.AppendLine($"重复导入（跳过）：新增={second.Inserted} 更新={second.Updated} 跳过={second.Skipped}");
            if (second.Inserted != 0 || second.Updated != 0 || second.Skipped != plan.Drafts.Count)
                throw new InvalidOperationException("重复导入未全部跳过");

            var expectedTitle = secondPlan.Drafts[0].Card.Title + "（更新验证）";
            secondPlan.Drafts[0].Card.Title = expectedTitle;
            var third = store.ImportCards(secondPlan.Drafts.Select(d => d.Card).ToList(), updateExisting: true);
            sb.AppendLine($"重复导入（更新）：新增={third.Inserted} 更新={third.Updated} 跳过={third.Skipped}");
            if (third.Inserted != 0 || third.Updated != plan.Drafts.Count)
                throw new InvalidOperationException("更新模式数量不符");
            var updatedCard = store.Cards.FirstOrDefault(c => c.SourceId == secondPlan.Drafts[0].Card.SourceId);
            if (updatedCard?.Title != expectedTitle) throw new InvalidOperationException("按卡片ID更新标题失败");
            if (store.Cards.Count != plan.Drafts.Count) throw new InvalidOperationException("更新后产生了额外卡片");
            sb.AppendLine("EXCEL-IMPORT-TEST-PASS");
        }
        catch (Exception ex) { sb.AppendLine("EXCEL-IMPORT-TEST-FAIL\n" + ex); }
        finally
        {
            var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "excel_import_test.txt");
            File.WriteAllText(report, sb.ToString());
            try { Directory.Delete(tempDir, true); } catch { }
            Current.Shutdown();
        }
    }

    private static void RunImportedFontNormalization(string? databasePath)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var store = new CardStore(databasePath, seedIfEmpty: false);
            sb.AppendLine($"数据库={store.DatabasePath}");
            var result = store.NormalizeImportedFonts();
            sb.AppendLine($"首次修复：扫描={result.Scanned} 更新={result.Updated} 无需修改={result.Unchanged}");
            sb.AppendLine($"备份={result.BackupPath}");
            var second = store.NormalizeImportedFonts();
            sb.AppendLine($"重复检查：扫描={second.Scanned} 更新={second.Updated} 无需修改={second.Unchanged}");
            if (second.Updated != 0) throw new InvalidOperationException("字体修复不是幂等操作");
            sb.AppendLine("FONT-NORMALIZATION-PASS");
        }
        catch (Exception ex) { sb.AppendLine("FONT-NORMALIZATION-FAIL\n" + ex); }
        finally
        {
            var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "font_fix_test.txt");
            File.WriteAllText(report, sb.ToString());
            Current.Shutdown();
        }
    }

    /// <summary>演示/宣传截图用的成套卡片（写入 CHATSNIPPET_DB 指向的临时库）</summary>
    /// <summary>自测用：造一份「测试连接」的诊断结果，不联网、不改表</summary>
    private static Services.FeishuBitable.DiagReport FakeDiag(bool allOk)
    {
        var specs = Services.FeishuBitable.SpecFields;
        var off = new Services.FeishuBitable.DiagTable
        {
            Title = "正式表",
            TableId = "tblXXXXXXXXXXXX01",
            Reachable = true,
            FieldsRead = true
        };
        foreach (var spec in specs)
        {
            if (!allOk && spec.Name == "作者")
            {
                off.Missing.Add(spec.Name);
                continue;
            }
            off.Names.Add(spec.Name);
        }
        off.Columns = off.Names.Count;
        if (!allOk)
        {
            off.StateNotes.Add("多了用不到的选项：已完成、已归档");
        }

        var r = new Services.FeishuBitable.DiagReport
        {
            Ok = true,
            Kind = allOk ? "" : "fields",
            Headline = allOk ? "连接正常，正式表的字段都齐" : "能连上，但正式表的列不齐",
            TokenKind = "应用身份"
        };
        r.Tables.Add(off);
        if (!allOk)
        {
            r.Verdict = "字段问题：缺 作者（多行文本）。";
            r.Advice = "应用身份没有「建列」权限，列只能在飞书界面手动加：打开表格 → 最右边「+」→ 字段名照抄、类型按下面的清单选，正式表要加。"
                       + "非关键列（如「作者」）缺了不阻断上传——速卡会自动去掉这列重试，但那个信息就写不进去；"
                       + "关键列（标题、正文、卡片码、更新时间）缺了同步会缺内容。";
        }
        r.Steps.Add(new Services.FeishuBitable.DiagStep
        {
            Ok = true, Title = "① 应用密钥",
            Detail = "已换到授权：应用身份", Badge = "通过"
        });
        r.Steps.Add(new Services.FeishuBitable.DiagStep
        {
            Ok = true, Title = "② 正式表",
            Detail = "读到了 " + off.Columns + " 列", Badge = "通过"
        });
        r.Steps.Add(new Services.FeishuBitable.DiagStep
        {
            Ok = allOk,
            Title = "③ 字段核对",
            Detail = allOk ? "标准 " + specs.Length + " 列都在，类型也对" : "缺 作者（多行文本）",
            Badge = allOk ? "通过" : "列不齐"
        });
        return r;
    }

    private static void PromoSeedCards(CardStore store)
    {
        store.Save(new Card
        {
            Title = "收款账户信息",
            Cat1 = "财务", Cat2 = "收款", Author = "示例用户", AuthorAt = DateTime.Now,
            KeywordsRaw = "收款\n账号\n开户行\n打款",
            Favorite = true,
            Blocks =
            {
                new ContentBlock
                {
                    Type = "text",
                    Content = "户名：示例公司\n账号：6222 0000 0000 0000\n开户行：中国工商银行 XX 支行\n转账请备注用途，便于对账。"
                }
            }
        });

        store.Save(new Card
        {
            Title = "公司地址与到访路线",
            Cat1 = "行政", Cat2 = "接待", Author = "小周", AuthorAt = DateTime.Now,
            KeywordsRaw = "地址\n怎么走\n地铁\n到访",
            Blocks =
            {
                new ContentBlock
                {
                    Type = "text",
                    Content = "地址：XX 市 XX 区 XX 路 88 号 12 层\n地铁 2 号线 XX 站 B 口，步行约 300 米\n到访请提前联系前台登记。"
                }
            }
        });

        var reimburse = new System.Windows.Documents.FlowDocument();
        var h1 = new System.Windows.Documents.Paragraph();
        h1.Inlines.Add(new System.Windows.Documents.Run("报销单据怎么交") { FontWeight = FontWeights.Bold, FontSize = 15 });
        reimburse.Blocks.Add(h1);
        reimburse.Blocks.Add(new System.Windows.Documents.Paragraph(
            new System.Windows.Documents.Run("1. 发票抬头、税号按公司标准填写")));
        reimburse.Blocks.Add(new System.Windows.Documents.Paragraph(
            new System.Windows.Documents.Run("2. 餐饮、交通类票据需备注事由")));
        reimburse.Blocks.Add(new System.Windows.Documents.Paragraph(
            new System.Windows.Documents.Run("3. 每月 25 日前提交当月票据")));
        store.Save(new Card
        {
            Title = "报销流程（简版）",
            Cat1 = "财务", Cat2 = "报销", Author = "财务小王", AuthorAt = DateTime.Now,
            KeywordsRaw = "报销\n发票\n流程",
            RichXaml = Services.RichTextConverter.Serialize(reimburse),
            PlainText = "报销流程（简版）\n1. 发票抬头、税号按公司标准填写\n2. 餐饮、交通类票据需备注事由\n3. 每月 25 日前提交当月票据"
        });

        var notice = new System.Windows.Documents.FlowDocument();
        var n1 = new System.Windows.Documents.Paragraph();
        n1.Inlines.Add(new System.Windows.Documents.Run("时间地点与报名方式") { FontWeight = FontWeights.Bold, FontSize = 15 });
        notice.Blocks.Add(n1);
        notice.Blocks.Add(new System.Windows.Documents.Paragraph(
            new System.Windows.Documents.Run("时间：周六 14:00—17:00\n地点：社区活动中心 3 楼\n内容：旧物交换、免费维修、亲子手工")));
        var n3 = new System.Windows.Documents.Paragraph();
        n3.Inlines.Add(new System.Windows.Documents.Run("报名请点："));
        notice.Blocks.Add(n3);
        store.Save(new Card
        {
            Title = "本周六社区活动安排",
            Cat1 = "行政", Cat2 = "通知",
            KeywordsRaw = "活动\n通知\n报名",
            RichXaml = Services.RichTextConverter.Serialize(notice),
            PlainText = "本周六社区活动安排\n时间：周六 14:00—17:00\n地点：社区活动中心 3 楼\n内容：旧物交换、免费维修、亲子手工"
        });

        store.Save(new Card
        {
            Title = "客服常用回复",
            Cat1 = "常用", Cat2 = "话术",
            KeywordsRaw = "话术\n回复\n客服",
            Blocks =
            {
                new ContentBlock
                {
                    Type = "text",
                    Content = "已收到，我们会在 24 小时内处理并回复您。\n如急需处理，请拨打电话 0000-0000000。"
                }
            }
        });

        store.Save(new Card
        {
            Title = "软件安装步骤",
            Cat1 = "IT", Cat2 = "软件",
            KeywordsRaw = "安装\n部署\n软件",
            Blocks =
            {
                new ContentBlock
                {
                    Type = "text",
                    Content = "1. 下载安装包，双击运行\n2. 选择安装目录，默认即可\n3. 安装完成后重启一次电脑\n4. 出现问题先看安装目录下的 log 文件"
                }
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private static void CaptureWindow(System.Windows.Window window, string path)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>先按 WPF 渲染整窗，再把 WebView2 的网页截图贴回它在窗口里的位置。</summary>
    private static void CaptureWindowWithWeb(System.Windows.Window window, System.Windows.FrameworkElement web, byte[]? pagePng, string path)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(bitmap, new System.Windows.Rect(0, 0, width, height));
            if (pagePng is { Length: > 0 })
            {
                try
                {
                    var preview = new System.Windows.Media.Imaging.BitmapImage();
                    preview.BeginInit();
                    preview.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    preview.StreamSource = new MemoryStream(pagePng);
                    preview.EndInit();
                    preview.Freeze();
                    var box = web.TransformToAncestor(window).TransformBounds(
                        new System.Windows.Rect(0, 0, web.ActualWidth, web.ActualHeight));
                    dc.DrawImage(preview, box);
                }
                catch { /* 贴图失败就只留 WPF 部分 */ }
            }
        }
        var final = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        final.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(final));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>抓屏（含 WebView2 这类独立 HWND 内容，RenderTargetBitmap 抓不到它）。</summary>
    private static void CaptureWindowScreen(System.Windows.Window window, string path)
    {
        window.UpdateLayout();
        var origin = window.PointToScreen(new System.Windows.Point(0, 0));
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen((int)origin.X, (int)origin.Y, 0, 0, new System.Drawing.Size(width, height));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>在视觉树里找第一个指定类型的子元素（诊断用）</summary>
    private static T? FindChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    /// <summary>整屏截图：右键菜单等弹出层不属于窗口视觉树，只能抓屏</summary>
    private static void CaptureScreen(string path)
    {
        var bounds = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>生成一张带中文的测试图片，用于验证系统 OCR 与图片文字搜索</summary>
    private static void CreateOcrSampleImage(string path)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 900, 320));
            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Microsoft YaHei"),
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            var rows = new[] { "工单号 A-2024-8871", "报销已通过，金额 1280 元", "如需修改请联系财务 张敏" };
            var y = 36.0;
            foreach (var row in rows)
            {
                var ft = new System.Windows.Media.FormattedText(row, System.Globalization.CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight, typeface, 34,
                    System.Windows.Media.Brushes.Black, 1.0);
                dc.DrawText(ft, new System.Windows.Point(40, y));
                y += 76;
            }
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(900, 320, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>生成一张超高测试图（≥2 个切片），验证长截图分片识别</summary>
    private static void CreateOcrTallImage(string path)
    {
        const int height = 5400;
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 900, height));
            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Microsoft YaHei"),
                System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            var marks = new (double Y, string Text)[]
            {
                (100, "顶部 单号 AAA111"),
                (2500, "中部 单号 BBB222"),
                (5000, "底部 单号 CCC333")
            };
            foreach (var (y, text) in marks)
            {
                var ft = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight, typeface, 34,
                    System.Windows.Media.Brushes.Black, 1.0);
                dc.DrawText(ft, new System.Windows.Point(40, y));
            }
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(900, height, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>图片文字识别自测：生成中文图片 → 系统 OCR → 写入 ocr_text → 搜索命中且不改更新时间</summary>
    private static void RunOcrTest()
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) =>
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var dir = Path.Combine(Path.GetTempPath(), "cs_ocr_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "cards.db");
        var imgPath = Path.Combine(dir, "sample.png");

        // 测试期间关掉自动排队，才能分别断言「识别前搜不到 / 识别后搜得到」
        var wasEnabled = Services.OcrQueue.Enabled;
        Services.OcrQueue.Enabled = false;
        try
        {
            var active = Services.OcrModels.Active;
            Check("识别模型已下载", Services.OcrService.Available,
                $"{active.Title} {active.SizeText} · {active.Engine} · {active.Dir}");
            Check("识别模型可加载", Services.OcrService.Ready,
                Services.OcrService.Ready ? Services.OcrService.EngineLabel : Services.OcrService.LastError);

            CreateOcrSampleImage(imgPath);
            var bytes = File.ReadAllBytes(imgPath);
            Check("测试图已生成", bytes.Length > 3000, $"{bytes.Length / 1024} KB · {imgPath}");

            var text = Services.OcrService.RecognizeAsync(bytes).GetAwaiter().GetResult();
            lines.Add("识别引擎：" + Services.OcrService.EngineLabel);
            lines.Add("识别文本：" + text.Replace("\r", "").Replace("\n", " / "));
            Check("识别出工单号 8871", text.Contains("8871"), "含 8871 = " + text.Contains("8871"));
            Check("识别出中文提示", text.Contains("报销"), "含 报销 = " + text.Contains("报销"));
            Check("识别出金额 1280", text.Contains("1280"), "含 1280 = " + text.Contains("1280"));

            // 长截图分片：5400 高，会切成多片识别
            var tallPath = Path.Combine(dir, "tall.png");
            CreateOcrTallImage(tallPath);
            var tall = Services.OcrService.RecognizeStableAsync(File.ReadAllBytes(tallPath)).GetAwaiter().GetResult();
            lines.Add("长截图识别：" + tall.Replace("\n", " / "));
            Check("长截图顶部内容", tall.Contains("顶部"), "含 顶部 = " + tall.Contains("顶部"));
            Check("长截图中部内容", tall.Contains("BBB222"), "含 BBB222 = " + tall.Contains("BBB222"));
            Check("长截图底部内容", tall.Contains("CCC333"), "含 CCC333 = " + tall.Contains("CCC333"));

            var store = new CardStore(dbPath, seedIfEmpty: false);
            var card = new Card
            {
                Title = "截图卡", Cat1 = "测试",
                Blocks = { new ContentBlock { Type = "img", Src = imgPath } }
            };
            store.Save(card);

            var beforeHits = store.Search("8871").Count;
            Check("识别前按图片文字搜不到", beforeHits == 0, $"命中 {beforeHits} 张");

            var beforeTime = store.Cards.First(c => c.Id == card.Id).UpdatedAt;
            store.SetOcrText(card.Id, text, "testkey");
            store.Reload();
            var after = store.Cards.First(c => c.Id == card.Id);
            var hits = store.Search("8871");
            Check("写入后 OCR 文本已入库", after.OcrText.Contains("8871"), $"{after.OcrText.Length} 字");
            Check("识别后搜索命中该卡", hits.Count == 1 && hits[0].Id == card.Id,
                $"命中 {hits.Count} 张 · 标题={hits.FirstOrDefault()?.Title ?? "无"}");
            Check("写入 OCR 不改更新时间", beforeTime == after.UpdatedAt,
                $"前={beforeTime:HH:mm:ss} 后={after.UpdatedAt:HH:mm:ss}");
            Check("正文仍为空（OCR 不进正文）", after.PlainText.Length == 0, $"正文长度={after.PlainText.Length}");
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  异常: " + ex);
        }
        finally
        {
            Services.OcrQueue.Enabled = wasEnabled;
        }

        var outPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "ocr_test.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, string.Join(Environment.NewLine, lines));
        Log("OCR 自测完成：" + outPath);
    }

    /// <summary>下载进度计数：Progress&lt;T&gt; 会走同步上下文，测试里用自建实现避免回调丢失</summary>
    private sealed class CountingProgress : IProgress<Services.OcrModels.Progress>
    {
        private int _count;
        private int _maxPercent;

        public int Count => Volatile.Read(ref _count);
        public int MaxPercent => Volatile.Read(ref _maxPercent);

        public void Report(Services.OcrModels.Progress value)
        {
            Interlocked.Increment(ref _count);
            int current;
            while (value.Percent > (current = Volatile.Read(ref _maxPercent)))
                Interlocked.CompareExchange(ref _maxPercent, value.Percent, current);
        }
    }

    /// <summary>
    /// 模型下载自测：把现有模型挪开 → 空目录重新下载（主源失败自动走备源）→ 校验大小 → 加载识别 → 恢复原模型。
    /// 全程不影响用户原有模型文件。profileId 省略时用当前激活的模型；测试期间会临时切换到该模型，结束后切回。
    /// </summary>
    private static void RunOcrModelTest(string? profileId = null)
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) =>
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var profile = Services.OcrModels.ById(profileId ?? Services.OcrModels.Active.Id);
        var previous = Services.OcrModels.Active;
        Services.OcrModels.SetActive(profile);
        var dir = profile.Dir;
        var bak = dir + ".bak";
        var moved = false;
        lines.Add($"测试模型：{profile.Title}（{profile.Engine} · {profile.SizeText} · {profile.Files.Length} 个文件）");
        try
        {
            if (Directory.Exists(bak)) Directory.Delete(bak, true);
            if (Directory.Exists(dir))
            {
                Directory.Move(dir, bak);
                moved = true;
            }
            Services.OcrService.ResetEngine();
            Check("清空模型后视为未下载", !Services.OcrService.Available, $"ActiveReady = {Services.OcrService.Available}");

            var progress = new CountingProgress();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (ok, message) = Services.OcrModels.DownloadAsync(profile, progress, CancellationToken.None)
                .GetAwaiter().GetResult();
            sw.Stop();
            Check("下载三个模型文件", ok,
                $"{message} · {sw.Elapsed.TotalSeconds:F1} 秒 · 进度回调 {progress.Count} 次，最高 {progress.MaxPercent}%");
            Check("下载后状态为已就绪", Services.OcrModels.IsReady(profile),
                $"{profile.SizeText} · {dir}");

            foreach (var file in profile.Files)
            {
                var path = Services.OcrModels.PathOf(profile, file);
                var size = File.Exists(path) ? new FileInfo(path).Length : -1;
                Check($"文件 {file.Name} 大小与清单一致", size == file.Size, $"{size} / {file.Size}");
            }

            Check("模型可加载", Services.OcrService.Ready, Services.OcrService.EngineLabel);

            var img = Path.Combine(Path.GetTempPath(), "cs_ocrmodel_" + Guid.NewGuid().ToString("N")[..6] + ".png");
            CreateOcrSampleImage(img);
            var text = Services.OcrService.RecognizeAsync(File.ReadAllBytes(img)).GetAwaiter().GetResult();
            lines.Add("识别文本：" + text.Replace("\n", " / "));
            Check("新下载的模型识别正常", text.Contains("8871") && text.Contains("报销"),
                "含 8871/报销 = " + (text.Contains("8871") && text.Contains("报销")));
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  异常: " + ex);
        }
        finally
        {
            Services.OcrService.ResetEngine();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 忽略清理失败 */ }
            if (moved)
            {
                try { Directory.Move(bak, dir); }
                catch (Exception ex) { lines.Add("WARN  恢复原模型失败: " + ex.Message); }
            }
            Services.OcrService.ResetEngine();
            Services.OcrModels.SetActive(previous);
            Services.OcrService.ResetEngine();
            if (moved)
            {
                lines.Add(Directory.Exists(dir) && Services.OcrModels.IsReady(profile) ? "PASS  原模型已恢复" : "FAIL  原模型未恢复");
                foreach (var f in profile.Files)
                {
                    var p = Services.OcrModels.PathOf(profile, f);
                    lines.Add($"{(File.Exists(p) && new FileInfo(p).Length == f.Size ? "PASS" : "FAIL")}  恢复后 {f.Name} 大小  {(File.Exists(p) ? new FileInfo(p).Length : -1)} / {f.Size}");
                }
            }
            else
            {
                lines.Add(Directory.Exists(dir) ? "WARN  测试前无该模型，测试目录未清理" : "PASS  测试前无该模型，测试下载的目录已清理");
            }
            lines.Add($"已切回：{Services.OcrModels.Active.Title}");
        }

        var outPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ChatSnippet", "ocr_model_test.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, string.Join(Environment.NewLine, lines));
        Log("OCR 模型下载自测完成：" + outPath);
    }

    /// <summary>
    /// 模型切换自测：同一张图先按标准模型识别，再切到高精度模型重扫，验证
    /// ① 切换后模型真的换了（引擎标签变化）② 卡片旧的 ocr_key 失效、被重新识别 ③ 正文与更新时间不变。
    /// 结束后切回原来的模型。
    /// </summary>
    private static void RunOcrSwitchTest()
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) =>
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var previous = Services.OcrModels.Active;
        var dir = Path.Combine(Path.GetTempPath(), "cs_ocrswitch_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var wasEnabled = Services.OcrQueue.Enabled;

        try
        {
            Check("标准模型已下载", Services.OcrModels.IsReady(Services.OcrModels.Mobile), Services.OcrModels.Mobile.Dir);
            Check("高精度模型已下载", Services.OcrModels.IsReady(Services.OcrModels.Server), Services.OcrModels.Server.Dir);
            if (!Services.OcrModels.IsReady(Services.OcrModels.Mobile) || !Services.OcrModels.IsReady(Services.OcrModels.Server))
            {
                lines.Add("SKIP  两套模型没都下载，切换测试跳过");
                return;
            }

            var img = Path.Combine(dir, "sample.png");
            CreateOcrSampleImage(img);
            var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
            var card = new Card
            {
                Title = "切换测试卡", Cat1 = "测试",
                Blocks = { new ContentBlock { Type = "img", Src = img } }
            };
            store.Save(card);
            var beforeTime = store.Cards.First(c => c.Id == card.Id).UpdatedAt;

            // ---- 第一轮：标准模型 ----
            Services.OcrModels.SetActive(Services.OcrModels.Mobile);
            Services.OcrService.ResetEngine();
            Services.OcrQueue.Store = store;
            Services.OcrQueue.Start(store);
            Services.OcrQueue.Enabled = true;
            var startDone = Services.OcrQueue.DoneCount;
            Services.OcrQueue.ScanMissing();
            var okMobile = WaitDone(startDone + 1, TimeSpan.FromMinutes(3));
            store.Reload();
            var afterMobile = store.Cards.First(c => c.Id == card.Id);
            Check("标准模型完成识别", okMobile && afterMobile.OcrText.Length > 0,
                $"{afterMobile.OcrText.Length} 字 · {Services.OcrService.EngineLabel}");
            Check("标准模型识别到 8871", afterMobile.OcrText.Contains("8871"), afterMobile.OcrText.Replace("\n", " / "));
            var mobileKey = afterMobile.OcrKey;
            var mobileText = afterMobile.OcrText;

            // ---- 第二轮：切到高精度模型，同一张卡应重新入队 ----
            Services.OcrModels.SetActive(Services.OcrModels.Server);
            Services.OcrService.ResetEngine();
            var startDone2 = Services.OcrQueue.DoneCount;
            Services.OcrQueue.ScanMissing();
            var okServer = WaitDone(startDone2 + 1, TimeSpan.FromMinutes(5));
            store.Reload();
            var afterServer = store.Cards.First(c => c.Id == card.Id);
            Check("切换后重新识别（指纹已按模型区分）", okServer && afterServer.OcrKey != mobileKey,
                $"前 {ShortKey(mobileKey)} → 后 {ShortKey(afterServer.OcrKey)}");
            Check("切换后识别文本非空", afterServer.OcrText.Length > 0, $"{afterServer.OcrText.Length} 字");
            Check("引擎标签已变成高精度", Services.OcrService.EngineLabel.Contains("server"),
                Services.OcrService.EngineLabel);
            lines.Add("标准模型文本：" + mobileText.Replace("\n", " / "));
            lines.Add("高精度文本：" + afterServer.OcrText.Replace("\n", " / "));
            Check("切换模型不改正文", afterServer.PlainText.Length == 0, $"正文长度={afterServer.PlainText.Length}");
            Check("切换模型不改更新时间", beforeTime == afterServer.UpdatedAt,
                $"前={beforeTime:HH:mm:ss} 后={afterServer.UpdatedAt:HH:mm:ss}");

            // ---- 切回标准模型：又应失效重识别 ----
            Services.OcrModels.SetActive(Services.OcrModels.Mobile);
            Services.OcrService.ResetEngine();
            var startDone3 = Services.OcrQueue.DoneCount;
            Services.OcrQueue.ScanMissing();
            var okBack = WaitDone(startDone3 + 1, TimeSpan.FromMinutes(3));
            store.Reload();
            var afterBack = store.Cards.First(c => c.Id == card.Id);
            Check("切回标准模型后再次重扫", okBack && afterBack.OcrKey == mobileKey,
                $"当前指纹 {ShortKey(afterBack.OcrKey)}");
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  异常: " + ex);
        }
        finally
        {
            Services.OcrQueue.Enabled = wasEnabled;
            Services.OcrQueue.Store = null;
            Services.OcrModels.SetActive(previous);
            Services.OcrService.ResetEngine();
            try { Directory.Delete(dir, true); } catch { /* 忽略清理失败 */ }
            lines.Add($"已切回：{Services.OcrModels.Active.Title}");
        }

        var outPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ChatSnippet", "ocr_switch_test.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, string.Join(Environment.NewLine, lines));
        Log("OCR 模型切换自测完成：" + outPath);
    }

    private static bool WaitDone(int target, TimeSpan timeout)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (Services.OcrQueue.DoneCount >= target) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    private static string ShortKey(string? key) =>
        string.IsNullOrEmpty(key) ? "—" : key.Length <= 8 ? key : key[..8];

    /// <summary>
    /// 单张图片识别基准：模型加载耗时、单次识别耗时、CPU 时间、内存峰值。
    /// 用 CHATSNIPPET_OCR_MODELS 指向另一套模型目录即可对比 mobile / server。
    /// </summary>
    private static void RunOcrBench(string imagePath, string? outPath)
    {
        var lines = new List<string>();
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        try
        {
            if (!File.Exists(imagePath))
            {
                lines.Add("FAIL  图片不存在：" + imagePath);
            }
            else
            {
                var bytes = File.ReadAllBytes(imagePath);
                lines.Add($"图片：{imagePath}（{bytes.Length / 1024.0:F0} KB）");
                lines.Add($"模型目录：{Services.OcrModels.Dir}");

                proc.Refresh();
                lines.Add($"加载前内存：{proc.WorkingSet64 / 1048576.0:F0} MB");

                var swLoad = System.Diagnostics.Stopwatch.StartNew();
                var ready = Services.OcrService.Ready;
                swLoad.Stop();
                proc.Refresh();
                lines.Add($"模型加载：{(ready ? "OK" : "失败：" + Services.OcrService.LastError)}，用时 {swLoad.ElapsedMilliseconds} ms，加载后内存 {proc.WorkingSet64 / 1048576.0:F0} MB");

                if (ready)
                {
                    var warm = Services.OcrService.Recognize(bytes);   // 预热，不计入耗时
                    proc.Refresh();
                    var wsWarm = proc.WorkingSet64;

                    var cpuBefore = proc.TotalProcessorTime;
                    var times = new List<long>();
                    var text = warm;
                    for (var i = 0; i < 3; i++)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        text = Services.OcrService.Recognize(bytes);
                        sw.Stop();
                        times.Add(sw.ElapsedMilliseconds);
                    }
                    var cpuUsed = proc.TotalProcessorTime - cpuBefore;
                    proc.Refresh();

                    var merged = text.Replace("\n", " / ");
                    lines.Add($"识别：{text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} 行 / {text.Replace("\n", "").Length} 字");
                    lines.Add($"单次耗时：{string.Join(" / ", times)} ms（中位 {times.OrderBy(t => t).ElementAt(times.Count / 2)} ms）");
                    lines.Add($"CPU 时间：3 次合计 {cpuUsed.TotalMilliseconds:F0} ms，单次约 {cpuUsed.TotalMilliseconds / 3:F0} ms（按单核折算 {cpuUsed.TotalMilliseconds / 3 / Math.Max(1, times.Average()) * 100:F0}%）");
                    lines.Add($"内存：预热后 {wsWarm / 1048576.0:F0} MB → 三轮后 {proc.WorkingSet64 / 1048576.0:F0} MB，进程峰值 {proc.PeakWorkingSet64 / 1048576.0:F0} MB");
                    lines.Add("文本前 200 字：" + merged[..Math.Min(200, merged.Length)]);
                }
            }
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  异常: " + ex);
        }

        var target = outPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "ocr_bench.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, string.Join(Environment.NewLine, lines));
        Log("OCR 基准测试完成：" + target);
    }

    /// <summary>造一张内嵌图片的富文本卡（XamlPackage base64），用于验证富文本截图的识别</summary>
    private static string BuildRichCardWithImage(string imgPath)
    {
        var doc = new System.Windows.Documents.FlowDocument();
        var para = new System.Windows.Documents.Paragraph();
        var bmp = new System.Windows.Media.Imaging.BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(imgPath);
        bmp.EndInit();
        bmp.Freeze();
        var image = new System.Windows.Controls.Image { Source = bmp, Width = 900 };
        para.Inlines.Add(new System.Windows.Documents.InlineUIContainer(image));
        doc.Blocks.Add(para);
        var range = new System.Windows.Documents.TextRange(doc.ContentStart, doc.ContentEnd);
        using var ms = new MemoryStream();
        range.Save(ms, System.Windows.DataFormats.XamlPackage);
        return Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>剪切板历史库（v1.2.0，独立于 cards.db）</summary>
    internal static Services.ClipStore? Clip { get; private set; }

    /// <summary>启动剪切板历史：建库 → 注入面板 → 按设置开监听</summary>
    private static void StartClipboard(MainWindow mw)
    {
        try
        {
            Clip = new Services.ClipStore(Services.ClipStore.DefaultPath);
            mw.Panel?.AttachClipStore(Clip);
            ApplyClipSettings(mw.Settings);
            Log($"剪切板历史已就绪：{Clip.DbPath}");
        }
        catch (Exception ex)
        {
            Log("剪切板历史启动失败: " + ex.Message);
        }
    }

    /// <summary>把设置里的剪切板参数应用到监听器（设置页改动即时生效）</summary>
    internal static void ApplyClipSettings(Services.AppSettings s)
    {
        Services.ClipWatcher.MaxItems = Math.Clamp(s.ClipMaxItems, 20, 2000);
        Services.ClipWatcher.MaxImages = Math.Clamp(s.ClipMaxImages, 0, 2000);
        Services.ClipWatcher.MaxBytes = Math.Max(5, Math.Min(4096, s.ClipMaxMB)) * 1024L * 1024;

        Services.ClipWatcher.IgnoredApps.Clear();
        foreach (var name in s.ClipIgnoreApps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Services.ClipWatcher.IgnoredApps.Add(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe");

        Services.ClipWatcher.Enabled = s.ClipEnabled;
        if (s.ClipEnabled && !Services.ClipWatcher.Running && Clip != null) Services.ClipWatcher.Start(Clip);
        else if (!s.ClipEnabled && Services.ClipWatcher.Running) Services.ClipWatcher.Stop();

        Clip?.EnforceLimits(Services.ClipWatcher.MaxItems, Services.ClipWatcher.MaxImages, Services.ClipWatcher.MaxBytes);
    }

    /// <summary>剪切板历史自测：入库/去重/富文本附件/图片/上限淘汰/清空 + 真实剪贴板采集链路</summary>
    private static void RunClipTest()
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) => lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var dir = Path.Combine(Path.GetTempPath(), "cs_clip_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var store = new Services.ClipStore(Path.Combine(dir, "clipboard.db"));
        try
        {
            var (added1, item1) = store.Add(new ClipDraft
                { Kind = "text", Text = "报销单号 A12345 提交成功", Source = "feishu.exe" });
            Check("纯文本入库", added1 && item1.Id > 0, $"id={item1.Id} kind={item1.Kind}");

            var (added2, _) = store.Add(new ClipDraft
                { Kind = "text", Text = "报销单号 A12345 提交成功", Source = "feishu.exe" });
            Check("同内容不重复入库", !added2 && store.Stats().Count == 1, $"count={store.Stats().Count}");

            var html = "<html><!--StartFragment--><b>加粗</b>正文<!--EndFragment--></html>";
            var (added3, rich) = store.Add(new ClipDraft
            {
                Kind = "rich", Text = "加粗正文", Html = html,
                Rtf = "{\\rtf1\\ansi 加粗正文}", Source = "chrome.exe"
            });
            Check("富文本入库并落附件", added3 && File.Exists(rich.AssetPath), $"asset={Path.GetFileName(rich.AssetPath)}");
            var payload = Services.ClipStore.ReadRich(rich);
            Check("富文本附件可读回", payload != null && payload.Html == html, $"htmlLen={payload?.Html.Length ?? 0}");

            var pngPath = Path.Combine(dir, "sample.png");
            CreateOcrSampleImage(pngPath);
            var (added4, img) = store.Add(new ClipDraft
            {
                Kind = "image", PngBytes = File.ReadAllBytes(pngPath), Width = 900, Height = 320,
                Source = "snippingtool.exe"
            });
            Check("图片入库", added4 && File.Exists(img.AssetPath), $"{img.SizeText} {img.Width}x{img.Height}");

            store.TogglePin(item1.Id);
            var removed = store.EnforceLimits(1, 10, 50L * 1024 * 1024);
            var stats = store.Stats();
            // 置顶不占额度：非置顶只留 1 条，置顶那条保留 → 总 2 条
            Check("上限淘汰且置顶豁免", stats.Count == 2 && removed == 1, $"淘汰 {removed} 条，剩 {stats.Count} 条（置顶 1 + 未置顶 1）");
            Check("置顶记录仍在", store.Query("", 10).Any(i => i.Id == item1.Id), "查询命中置顶那条");

            var clearedPinned = store.Clear(keepPinned: true);
            Check("清空保留置顶", store.Stats().Count == 1 && clearedPinned == 1, $"删除 {clearedPinned} 条，剩 {store.Stats().Count} 条");
            var clearedAll = store.Clear(keepPinned: false);
            Check("清空全部", store.Stats().Count == 0 && clearedAll == 1, $"删除 {clearedAll} 条");
        }
        catch (Exception ex) { Check("存储层自测", false, ex.Message); }

        // 真实剪贴板链路：文字（测完还原用户剪贴板）
        var backup = "";
        try { backup = System.Windows.Clipboard.GetText(); } catch { /* 无文本剪贴板 */ }
        try
        {
            Services.ClipboardService.SetTextWithRetry("clip-test 剪贴板采集验证");
            Thread.Sleep(200);
            var capStore = new Services.ClipStore(Path.Combine(dir, "cap.db"));
            var ok = Services.ClipWatcher.CaptureCurrent(capStore);
            var rows = capStore.Query("", 5);
            Check("监听链路读到系统剪贴板", ok && rows.Count == 1 && rows[0].Text.Contains("clip-test"),
                $"rows={rows.Count} text={(rows.Count > 0 ? rows[0].Summary : "-")}");
            Services.ClipWatcher.CaptureCurrent(capStore);
            Check("同内容二次采集不增行", capStore.Query("", 5).Count == 1, $"count={capStore.Query("", 5).Count}");
        }
        catch (Exception ex) { Check("监听链路读到系统剪贴板", false, ex.Message); }

        // 真实剪贴板链路：图片（CF_DIB → PNG）
        try
        {
            var wb = new System.Windows.Media.Imaging.WriteableBitmap(120, 80, 96, 96,
                System.Windows.Media.PixelFormats.Bgr32, null);
            // 用产品自己的 Win32 直写路径放一张测试图（BMP 去 14 字节文件头即 CF_DIB），
            // 不走 OLE 的 Clipboard.SetImage——本进程里 OLE 剪贴板可能被早先的复制动作占住。
            var set = false;
            try
            {
                var enc = new System.Windows.Media.Imaging.BmpBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(wb));
                using var ms = new MemoryStream();
                enc.Save(ms);
                var bmp = ms.ToArray();
                var dib = new byte[bmp.Length - 14];
                Array.Copy(bmp, 14, dib, 0, dib.Length);
                Services.Win32Clipboard.SetItems(new[] { (Services.Win32Clipboard.CF_DIB, dib) });
                set = true;
            }
            catch (Exception exSet) { App.Log("测试图写入失败: " + exSet.Message); }
            if (!set)
            {
                Check("剪贴板图片可采集（CF_DIB→PNG）", false, "系统剪贴板被其他程序持续占用，写入测试图片失败");
            }
            else
            {
                Thread.Sleep(200);
                var imgStore = new Services.ClipStore(Path.Combine(dir, "img.db"));
                var ok = Services.ClipWatcher.CaptureCurrent(imgStore);
                var rows = imgStore.Query("", 5);
                Check("剪贴板图片可采集（CF_DIB→PNG）",
                    ok && rows.Count == 1 && rows[0].Kind == "image" && File.Exists(rows[0].AssetPath),
                    $"kind={(rows.Count > 0 ? rows[0].Kind : "-")} size={(rows.Count > 0 ? rows[0].SizeText : "-")}");
            }
        }
        catch (Exception ex) { Check("剪贴板图片可采集（CF_DIB→PNG）", false, ex.Message); }
        finally
        {
            try
            {
                if (string.IsNullOrEmpty(backup)) System.Windows.Clipboard.Clear();
                else System.Windows.Clipboard.SetText(backup);
            }
            catch { /* 还原失败不影响结论 */ }
        }

        // 复制回剪贴板：文本 / 富文本 / 图片三种形态都要能被聊天软件读到
        try
        {
            var s = new Services.ClipStore(Path.Combine(dir, "copyback.db"));
            var (_, tItem) = s.Add(new ClipDraft { Kind = "text", Text = "复制回文本验证" });
            Services.ClipboardService.CopyClip(tItem);
            Thread.Sleep(150);
            Check("文本可复制回剪贴板", System.Windows.Clipboard.GetText() == "复制回文本验证",
                $"clip={System.Windows.Clipboard.GetText()}");

            var (_, rItem) = s.Add(new ClipDraft
            {
                Kind = "rich",
                Text = "富文本复制回验证",
                Html = "<html><body><!--StartFragment--><b>富文本复制回验证</b><!--EndFragment--></body></html>",
                Rtf = "{\\rtf1\\ansi 富文本复制回验证}"
            });
            Services.ClipboardService.CopyClip(rItem);
            Thread.Sleep(150);
            var htmlBack = System.Windows.Clipboard.GetData("HTML Format") as string ?? "";
            Check("富文本可复制回剪贴板（HTML+纯文本）",
                System.Windows.Clipboard.GetText().Contains("富文本复制回验证") && htmlBack.Contains("StartFragment"),
                $"htmlLen={htmlBack.Length}");

            var png2 = Path.Combine(dir, "copyback.png");
            CreateOcrSampleImage(png2);
            var (_, iItem) = s.Add(new ClipDraft
            {
                Kind = "image", PngBytes = File.ReadAllBytes(png2), Width = 900, Height = 320
            });
            Services.ClipboardService.CopyClip(iItem);
            Thread.Sleep(150);
            var img = System.Windows.Clipboard.GetImage();
            Check("图片可复制回剪贴板", img != null && img.PixelWidth == 900, $"w={img?.PixelWidth ?? 0}");
        }
        catch (Exception ex) { Check("复制回剪贴板", false, ex.Message); }

        // 端到端：模拟 QQ/飞书「先纯文本、几十毫秒后补 HTML」的两次广播，应只入一条
        try
        {
            var liveStore = new Services.ClipStore(Path.Combine(dir, "live.db"));
            Services.ClipWatcher.Start(liveStore);
            var finished = false;
            var writer = new Thread(() =>
            {
                try
                {
                    Thread.Sleep(400);
                    Services.ClipboardService.SetTextWithRetry("端到端合并测试");
                    Thread.Sleep(60); // 落在 50ms 补齐窗口之后、第二条广播之前
                    var html = "<html><!--StartFragment--><b>端到端合并测试</b><!--EndFragment--></html>";
                    Services.Win32Clipboard.SetItems(new[]
                    {
                        (Services.Win32Clipboard.CF_UNICODETEXT, Services.Win32Clipboard.Unicode("端到端合并测试")),
                        (Services.Win32Clipboard.Register("HTML Format"), Services.Win32Clipboard.Utf8(html)),
                    });
                }
                catch (Exception ex) { Log("端到端写入失败: " + ex.Message); }
                finally
                {
                    Thread.Sleep(1400);
                    finished = true;
                }
            });
            writer.IsBackground = true;
            writer.Start();

            // 必须有消息泵，消息专用窗口才收得到 WM_CLIPBOARDUPDATE
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(60), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => { if (finished) frame.Continue = false; },
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();

            Services.ClipWatcher.Stop();
            var liveRows = liveStore.Query("", 10);
            Check("一次复制（文本+HTML 两次广播）只入一条",
                liveRows.Count == 1 && liveRows[0].Kind == "rich",
                $"rows={liveRows.Count} kind={(liveRows.Count > 0 ? liveRows[0].Kind : "-")}");
        }
        catch (Exception ex) { Check("一次复制（文本+HTML 两次广播）只入一条", false, ex.Message); }

        foreach (var line in lines) Log(line);
        var pass = lines.Count(l => l.StartsWith("PASS"));
        Log($"clip-test 结果：{pass}/{lines.Count} 通过");
        try { File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "clip_test.txt"), string.Join(Environment.NewLine, lines)); }
        catch { /* 写盘失败忽略 */ }
    }

    /// <summary>演示：给临时剪切板库塞几条典型记录（文本 / 富文本 / 图片 / 置顶）</summary>
    private static void SeedClipDemo(Services.ClipStore store)
    {
        store.Add(new ClipDraft
        {
            Kind = "text",
            Text = "报销单号 A12345 已提交，财务审核中，预计 3 个工作日到账。",
            Source = "feishu.exe"
        });
        store.Add(new ClipDraft
        {
            Kind = "rich",
            Text = "活动通知：本周五 14:00 全员培训，地点 3F 大会议室。",
            Html = "<html><!--StartFragment--><b>活动通知</b><br/>本周五 14:00 全员培训，地点 3F 大会议室。<!--EndFragment--></html>",
            Rtf = "{\\rtf1\\ansi 活动通知}",
            Source = "chrome.exe"
        });
        var pngPath = Path.Combine(Path.GetTempPath(), "cs_clipdemo.png");
        CreateOcrSampleImage(pngPath);
        store.Add(new ClipDraft
        {
            Kind = "image",
            PngBytes = File.ReadAllBytes(pngPath),
            Width = 900,
            Height = 320,
            Source = "snippingtool.exe"
        });
        store.Add(new ClipDraft
        {
            Kind = "text",
            Text = "常用回复：已收到，稍后同步处理结果，感谢配合。",
            Source = "qq.exe"
        });
        var oldest = store.Query("", 10).LastOrDefault();
        if (oldest != null) store.TogglePin(oldest.Id);
    }

    /// <summary>后台队列自测：卡片保存 → 自动排队识别 → 写回 ocr_text，无需手工调用</summary>
    private static void RunOcrQueueTest()
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) =>
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var dir = Path.Combine(Path.GetTempPath(), "cs_ocrq_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "cards.db");
        var imgPath = Path.Combine(dir, "sample.png");

        var wasEnabled = Services.OcrQueue.Enabled;
        try
        {
            CreateOcrSampleImage(imgPath);
            var store = new CardStore(dbPath, seedIfEmpty: false);
            Services.OcrQueue.Enabled = true;
            Services.OcrQueue.Start(store);

            var baselines = Services.OcrQueue.DoneCount;
            var directBytes = File.ReadAllBytes(imgPath);
            var direct = Services.OcrService.RecognizeAsync(directBytes).GetAwaiter().GetResult();
            lines.Add("引擎：" + Services.OcrService.EngineLabel);
            lines.Add("直接识别：" + direct.Replace("\n", " / "));

            var card = new Card
            {
                Title = "自动识别卡",
                Blocks = { new ContentBlock { Type = "img", Src = imgPath } }
            };
            store.Save(card);
            Check("保存后进入识别队列", true, $"卡片 {card.Id} 已保存，等待后台识别");

            // 富文本卡：截图内嵌在 XamlPackage 里（真实使用中最常见）
            string rich = "";
            var sta = new Thread(() => rich = BuildRichCardWithImage(imgPath));
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            var richCard = new Card { Title = "富文本截图卡", RichXaml = rich };
            store.Save(richCard);
            Check("富文本卡内嵌图片可解析", !string.IsNullOrWhiteSpace(rich),
                $"XamlPackage {rich.Length} 字符，内嵌图 {Services.OcrService.TryReadRichImages(rich).Count} 张");

            var deadline = DateTime.Now.AddSeconds(90);
            while (DateTime.Now < deadline && Services.OcrQueue.DoneCount < baselines + 2) Thread.Sleep(300);

            store.Reload();
            var after = store.Cards.FirstOrDefault(c => c.Id == card.Id);
            var ok = after != null && after.OcrText.Contains("8871");
            Check("后台自动识别并写回（图片块卡）", ok, ok ? after!.OcrText.Replace("\n", " / ") : (after?.OcrText.Replace("\n", " / ") ?? "空"));
            Check("自动识别不改更新时间", after != null && after.UpdatedAt.ToShortTimeString() == card.UpdatedAt.ToShortTimeString(),
                $"卡片更新时间={after?.UpdatedAt:HH:mm:ss}");

            var richAfter = store.Cards.FirstOrDefault(c => c.Id == richCard.Id);
            var richOk = richAfter != null && richAfter.OcrText.Contains("8871");
            Check("后台自动识别并写回（富文本卡）", richOk,
                richOk ? richAfter!.OcrText.Replace("\n", " / ") : (richAfter?.OcrText.Replace("\n", " / ") ?? "空"));

            var hits = store.Search("8871").ToList();
            Check("识别后搜索命中两张", hits.Count == 2, $"命中 {hits.Count} 张：{string.Join("、", hits.Select(h => h.Title))}");

            var doneBefore = Services.OcrQueue.DoneCount;
            if (after != null) store.Save(after);
            Thread.Sleep(2000);
            Check("同一批图片不重复识别", Services.OcrQueue.DoneCount == doneBefore,
                $"识别次数 {doneBefore} → {Services.OcrQueue.DoneCount}");
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  异常: " + ex);
        }
        finally
        {
            Services.OcrQueue.Enabled = wasEnabled;
        }

        var outPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "ocr_queue_test.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, string.Join(Environment.NewLine, lines));
        Log("OCR 队列自测完成：" + outPath);
    }

    /// <summary>卡片右键菜单的数据行为自测：移动分类不改更新时间、复制为新卡片、删除</summary>
    private static void RunCardMenuTest()
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) =>
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");

        var dbPath = Path.Combine(Path.GetTempPath(), "cs_cardmenu_" + Guid.NewGuid().ToString("N")[..8], "cards.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        try
        {
            var store = new CardStore(dbPath, seedIfEmpty: false);
            var card = new Card
            {
                Title = "测试卡", Cat1 = "财务", Cat2 = "报销", Cat3 = "差旅",
                KeywordsRaw = "报销\n差旅",
                Blocks = { new ContentBlock { Type = "text", Content = "正文内容不变" } }
            };
            store.Save(card);
            var timeBefore = card.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss");
            var id = card.Id;
            Check("新建卡片", id > 0, $"id={id}");

            store.MoveCategory(card, "行政", "通知", "");
            var moved = store.Cards.FirstOrDefault(c => c.Id == id);
            Check("移动到分类（三级→两级）",
                moved != null && moved.Cat1 == "行政" && moved.Cat2 == "通知" && moved.Cat3 == "",
                $"当前分类={moved?.CategoryPath ?? "缺失"}");
            Check("移动分类不改更新时间", moved != null && moved.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss") == timeBefore,
                $"移动前={timeBefore} 移动后={moved?.UpdatedAt:yyyy-MM-dd HH:mm:ss}");
            Check("移动分类不动正文", moved != null && moved.FullPreviewText.Contains("正文内容不变"),
                $"正文={moved?.FullPreviewText}");

            store.MoveCategory(moved!, "行政", "", "");
            var toLevel1 = store.Cards.FirstOrDefault(c => c.Id == id);
            Check("移动到一级分类", toLevel1 != null && toLevel1.Cat1 == "行政" && toLevel1.Cat2 == "" && toLevel1.Cat3 == "",
                $"当前分类={toLevel1?.CategoryPath ?? "缺失"}");

            store.Delete(toLevel1!.Id);
            Check("删除卡片", store.Cards.Count == 0, $"删除后共 {store.Cards.Count} 张");
        }
        catch (Exception ex)
        {
            lines.Add("FAIL  自测异常: " + ex);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(dbPath)!, true); } catch { }
        }

        var outPath = Path.Combine(Path.GetDirectoryName(LogPath)!, "card_menu_test.txt");
        File.WriteAllText(outPath, string.Join("\n", lines) + "\n");
        Log("卡片菜单自测完成: " + string.Join(" / ", lines.Select(l => l[..4])));
        Current.Shutdown();
    }

    /// <summary>读悬浮球当前底色，验证是否跟着强调色主题走</summary>
    private static string BalloonColorOf(Window? window)
    {
        if (window?.Content is System.Windows.Controls.Border b && b.Background is System.Windows.Media.SolidColorBrush sb)
            return sb.Color.ToString();
        return "(取不到)";
    }

    /// <summary>v1.2.20 自测：设置页 7 页是否都能打开，切主题后导航/悬浮球颜色是否跟着变</summary>
    private static void RunThemeSwitchTest(MainWindow mw)
    {
        var lines = new List<string>();
        void Check(string name, bool ok, string detail) => lines.Add($"{(ok ? "PASS" : "FAIL")} {name}：{detail}");

        Views.SettingsWindow? win = null;
        try
        {
            win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
        }
        catch (Exception ex)
        {
            lines.Add("FAIL 创建设置窗口：" + ex.Message);
        }

        if (win == null)
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(LogPath)!, "theme_switch_test.txt"), string.Join("\n", lines) + "\n");
            Current.Shutdown();
            return;
        }

        try
        {
            win.Show();
            Check("页面数量", win.DemoPageCount == 7, $"共 {win.DemoPageCount} 页");
            var names = new[] { "通用", "剪贴板", "搜索与识别", "快捷键", "连接器", "数据", "关于" };
            for (var i = 0; i < names.Length; i++)
            {
                win.OpenPageByIndex(i);
                Check("第 " + (i + 1) + " 页", win.DemoPageTitle == names[i], win.DemoPageTitle);
            }

            win.OpenGeneralPage();
            win.DemoPickAccent(Services.Theme.Blue);
            var navBlue = win.DemoNavColor;
            Check("切 Win11 蓝", Services.Theme.Current == Services.Theme.Blue && navBlue == "#FFE8F1FA", $"当前主题 {Services.Theme.Current}，导航底色 {navBlue}");

            win.DemoPickAccent(Services.Theme.Purple);
            var navPurple = win.DemoNavColor;
            Check("切回速卡紫", Services.Theme.Current == Services.Theme.Purple && navPurple == "#FFEFEBFD", $"当前主题 {Services.Theme.Current}，导航底色 {navPurple}");
        }
        catch (Exception ex)
        {
            lines.Add("FAIL 异常：" + ex);
        }
        finally
        {
            try { win.Close(); } catch { }
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(LogPath)!, "theme_switch_test.txt"), string.Join("\n", lines) + "\n");
            Log("主题/页面自测: " + string.Join(" / ", lines.Select(l => l[..4])));
            Current.Shutdown();
        }
    }

    private static async Task RunExcelPreviewDemoAsync(MainWindow mw, string excelPath)
    {
        try
        {
            var settings = new Views.SettingsWindow(mw.Settings, mw)
            { Left = 40, Top = 40, Topmost = true };
            settings.Show();
            settings.OpenDataPage();
            await Task.Delay(500);
            CaptureWindow(settings, Path.Combine(Directory.GetCurrentDirectory(), "shot_excel_settings.png"));

            var plan = await Services.ExcelImportService.LoadAsync(excelPath, mw.Store);
            var preview = new Views.ExcelImportPreviewWindow(plan, mw.Store, mw)
            { Owner = settings, Left = 900, Top = 120, Topmost = true };
            preview.Show();
            await Task.Delay(800);
            CaptureWindow(preview, Path.Combine(Directory.GetCurrentDirectory(), "shot_excel_preview.png"));
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "excel_preview_error.txt"), ex.ToString());
        }
        finally { Current.Shutdown(); }
    }

    /// <summary>格式按钮真键盘自测：真点击工具栏 + SendKeys 输入，检查首字是否立即带上格式</summary>
    private static void RunLiveFormatTest(MainWindow mw)
    {
        var sb = new System.Text.StringBuilder();
        var editor = new Views.RichCardEditor(mw.Store, null) { Left = 60, Top = 60 };
        editor.Show();
        editor.Activate();
        var t = typeof(Views.RichCardEditor);
        string Pending(string field)
        {
            var fi = t.GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return fi?.GetValue(editor)?.ToString() ?? "null";
        }
        string DumpDoc()
        {
            var doc = editor.EditorBox.Document;
            var lines = new List<string>();
            foreach (var block in doc.Blocks.OfType<System.Windows.Documents.Paragraph>())
            {
                var runs = block.Inlines.OfType<System.Windows.Documents.Run>()
                    .Select(r => $"{r.Text}({r.FontWeight}/{(r.FontStyle == System.Windows.FontStyles.Italic ? "I" : "n")}{(r.TextDecorations?.Count > 0 ? "/" + string.Join(",", r.TextDecorations.Select(d => d.Location)) : "")})");
                lines.Add(string.Join(" + ", runs));
            }
            return string.Join(" | ", lines);
        }
        void Click(System.Windows.Controls.Button b)
            => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        // 模拟真实输入链路：先 PreviewTextInput（我们的处理器），未被处理再交给 TextInput（TextEditor 原生插入）
        void TypeText(string s)
        {
            var preview = new System.Windows.Input.TextCompositionEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, editor.EditorBox, s))
            { RoutedEvent = System.Windows.UIElement.PreviewTextInputEvent };
            editor.EditorBox.RaiseEvent(preview);
            if (preview.Handled) return;
            var input = new System.Windows.Input.TextCompositionEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, editor.EditorBox, s))
            { RoutedEvent = System.Windows.UIElement.TextInputEvent };
            editor.EditorBox.RaiseEvent(input);
            // 排空队列：格式补写排在 Input 优先级
            editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }

        try
        {
            editor.EditorBox.Document = new System.Windows.Documents.FlowDocument(
                new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
            var p = (System.Windows.Documents.Paragraph)editor.EditorBox.Document.Blocks.FirstBlock;
            editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
            editor.EditorBox.Focus();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                () => { }, System.Windows.Threading.DispatcherPriority.Loaded);

            sb.AppendLine($"[点击前] Bold={editor.BoldBtn.Tag ?? "off"} pending={Pending("_typingBold")} 焦点={editor.EditorBox.IsKeyboardFocusWithin}");
            Click(editor.BoldBtn);
            sb.AppendLine($"[点击后] Bold={editor.BoldBtn.Tag ?? "off"} pending={Pending("_typingBold")} 焦点={editor.EditorBox.IsKeyboardFocusWithin}");
            TypeText("a");
            sb.AppendLine($"[输入a] 文档={DumpDoc()} pending={Pending("_typingBold")}");
            TypeText("b");
            sb.AppendLine($"[输入b] 文档={DumpDoc()} pending={Pending("_typingBold")}");
            TypeText("c");
            sb.AppendLine($"[输入c] 文档={DumpDoc()} pending={Pending("_typingBold")}");
            sb.AppendLine($"[abc后] 选区文本={(editor.EditorBox.Selection.IsEmpty ? "(空)" : editor.EditorBox.Selection.Text)}");

            // 关闭加粗后再输入
            Click(editor.BoldBtn);
            sb.AppendLine($"[关闭点击后] Bold={editor.BoldBtn.Tag ?? "off"} pending={Pending("_typingBold")}");
            TypeText("d");
            sb.AppendLine($"[输入d] 文档={DumpDoc()}");

            // 斜体 / 下划线 / 删除线 各自开启->首字生效，再关闭->后续字不带格式
            Click(editor.ItalicBtn);
            TypeText("e");
            sb.AppendLine($"[斜体开+输入e] 文档={DumpDoc()}");
            Click(editor.ItalicBtn);
            TypeText("f");
            sb.AppendLine($"[斜体关+输入f] 文档={DumpDoc()}");
            Click(editor.UnderlineBtn);
            TypeText("g");
            sb.AppendLine($"[下划线开+输入g] 文档={DumpDoc()}");
            Click(editor.UnderlineBtn);
            TypeText("h");
            sb.AppendLine($"[下划线关+输入h] 文档={DumpDoc()}");
            Click(editor.StrikeBtn);
            TypeText("i");
            sb.AppendLine($"[删除线开+输入i] 文档={DumpDoc()}");
            Click(editor.StrikeBtn);
            TypeText("j");
            sb.AppendLine($"[删除线关+输入j] 文档={DumpDoc()}");
            // 中文（输入法上屏形态）也走同一路
            Click(editor.BoldBtn);
            TypeText("中文");
            sb.AppendLine($"[中文加粗] 文档={DumpDoc()}");

            editor.Close();
            sb.AppendLine("LIVE-FMT-TEST-DONE");
        }
        catch (Exception ex) { sb.AppendLine("ERROR: " + ex); }
        finally
        {
            File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ChatSnippet", "live_fmt_test.txt"), sb.ToString());
            Current.Shutdown();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 所有窗口（含代码里新建的对话框）统一挂同一个图标，避免个别窗口显示默认图标
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window w && w.Icon == null) w.Icon = AppIcon;
            }));

        // 单实例：多开会造成各自内存缓存不一致（新卡片互相看不见）、热键冲突；诊断/演示参数放行
        if (e.Args.Length == 0)
        {
            _instanceMutex = new System.Threading.Mutex(true, "Global\\ChatSnippet_SingleInstance", out var createdNew);
            if (!createdNew)
            {
                System.Windows.MessageBox.Show($"{DisplayName}已在运行中，无需重复启动。\n可通过快捷键或右下角悬浮球打开面板。",
                    DisplayName, MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }
        DispatcherUnhandledException += (_, ex) =>
        {
            Log("未处理UI异常: " + ex.Exception);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            Log("未处理异常: " + ex.ExceptionObject);
        Log("==== 启动 ====");

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 主窗口仅作为热键/托盘宿主，隐藏到屏幕外
        var mw = new MainWindow();
        // 强调色主题（紫 / Win11 蓝）在建任何窗口前落到应用资源，之后切换走 Theme.Apply 热更新
        Services.Theme.Apply(mw.Settings.AccentTheme);
        if (e.Args.Contains("--accent-blue")) Services.Theme.Apply(Services.Theme.Blue);   // 截图/演示用：强制蓝色主题
        if (e.Args.Contains("--accent-purple")) Services.Theme.Apply(Services.Theme.Purple);
        MainWindow = mw;
        mw.Show();
        mw.Hide();
        Log("主窗口已就绪，热键与托盘已注册");

        // 分段粘贴队列：全局键盘监听 + 右下进度提示窗 + 前台窗口目标跟踪
        Services.KeyboardHook.Install();
        Services.ForegroundTracker.Install();
        var queueHint = new Views.QueueHintWindow();
        Services.PasteQueue.Changed += () => Dispatcher.Invoke(queueHint.UpdateState);

        // 图片文字识别：先在队列启动前恢复用户选定的模型（标准 / 高精度），再按开关补扫
        // 诊断/演示参数（--xxx）不动真实队列，避免测试数据与用户真实卡片串在一起
        Services.OcrModels.SetActive(mw.Settings.OcrModel);
        if (!e.Args.Any(a => a.StartsWith("--", StringComparison.Ordinal)))
        {
            Services.OcrQueue.Enabled = mw.Settings.AutoOcr;
            Services.OcrQueue.Start(mw.Store);
            Services.OcrQueue.CardsUpdated += () => mw.Dispatcher.BeginInvoke(new Action(mw.RefreshCardsQuiet));
            if (mw.Settings.AutoOcr) Services.OcrQueue.ScanMissing();

            // 剪切板历史（v1.2.0）：独立库、独立监听，与卡片模块无耦合
            StartClipboard(mw);
        }

        // 演示：图片卡靠 OCR 文本被搜到（搜索框输入截图里的单号）
        if (e.Args.Contains("--demo-ocr-search"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "cs_ocrdemo_" + Guid.NewGuid().ToString("N")[..6]);
                    Directory.CreateDirectory(dir);
                    var img = Path.Combine(dir, "sample.png");
                    CreateOcrSampleImage(img);

                    var store = mw.Store;
                    foreach (var old in store.Cards.ToList()) store.Delete(old.Id);
                    var card = new Card
                    {
                        Title = "报销进度截图", Cat1 = "财务", Cat2 = "报销",
                        Blocks = { new ContentBlock { Type = "img", Src = img } }
                    };
                    store.Save(card);
                    store.Save(new Card { Title = "报销制度说明", Cat1 = "财务", Cat2 = "报销",
                        Blocks = { new ContentBlock { Type = "text", Content = "差旅报销需在出差结束后 7 天内提交。" } } });

                    var text = await Task.Run(() => Services.OcrService
                        .RecognizeStableAsync(File.ReadAllBytes(img)).GetAwaiter().GetResult());
                    store.SetOcrText(card.Id, text, "demo");
                    store.Reload();
                    lines.Add("OCR 文本：" + text.Replace("\n", " / "));

                    mw.RefreshCards();
                    var panel = mw.Panel!;
                    panel.ShowAtCursor();
                    await Task.Delay(600);
                    lines.Add(panel.DemoSearch("8871"));
                    await Task.Delay(700);
                    CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_ocr_search.png"));
                }
                catch (Exception ex) { lines.Add("异常: " + ex); }
                finally
                {
                    var outPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "ocr_search_test.txt");
                    File.WriteAllText(outPath, string.Join(Environment.NewLine, lines));
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        if (e.Args.Contains("--ocr-queue-test"))
        {
            try { Task.Run(RunOcrQueueTest).Wait(TimeSpan.FromSeconds(120)); }
            catch (Exception ex) { Log("OCR 队列自测异常: " + ex); }
            Shutdown();
            return;
        }
        if (e.Args.Contains("--ocr-test"))
        {
            // 识别是 CPU 密集运算：放到线程池跑，避免 UI 线程等待造成死锁
            try { Task.Run(RunOcrTest).Wait(TimeSpan.FromSeconds(120)); }
            catch (Exception ex) { Log("OCR 自测异常: " + ex); }
            Shutdown();
            return;
        }
        if (e.Args.Contains("--ocr-model-test"))
        {
            var mi = Array.IndexOf(e.Args, "--ocr-model-test");
            var prof = mi + 1 < e.Args.Length && !e.Args[mi + 1].StartsWith("--") ? e.Args[mi + 1] : null;
            try { Task.Run(() => RunOcrModelTest(prof)).Wait(TimeSpan.FromMinutes(20)); }
            catch (Exception ex) { Log("OCR 模型下载自测异常: " + ex); }
            Shutdown();
            return;
        }
        if (e.Args.Contains("--ocr-switch-test"))
        {
            try { Task.Run(RunOcrSwitchTest).Wait(TimeSpan.FromMinutes(20)); }
            catch (Exception ex) { Log("OCR 模型切换自测异常: " + ex); }
            Shutdown();
            return;
        }
        // 诊断：单张图片识别基准（测耗时与内存），可配合 CHATSNIPPET_OCR_MODELS 指向另一套模型做对比
        var benchIndex = Array.IndexOf(e.Args, "--ocr-bench");
        if (benchIndex >= 0 && benchIndex + 1 < e.Args.Length)
        {
            var benchOut = benchIndex + 2 < e.Args.Length && !e.Args[benchIndex + 2].StartsWith("--")
                ? e.Args[benchIndex + 2]
                : null;
            try { Task.Run(() => RunOcrBench(e.Args[benchIndex + 1], benchOut)).Wait(TimeSpan.FromMinutes(15)); }
            catch (Exception ex) { Log("OCR 基准测试异常: " + ex); }
            Shutdown();
            return;
        }
        // 自测：把内置的搭建手册导出到指定路径（验证单文件 exe 里确实带着手册）
        var handbookIndex = Array.IndexOf(e.Args, "--export-handbook");
        if (handbookIndex >= 0 && handbookIndex + 1 < e.Args.Length)
        {
            var target = e.Args[handbookIndex + 1];
            try
            {
                var asm = typeof(App).Assembly;
                var res = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("飞书多维表格搭建手册.md", StringComparison.Ordinal));
                if (res == null) throw new InvalidOperationException("程序集里没有内置手册资源");
                using (var s = asm.GetManifestResourceStream(res)!)
                using (var f = File.Create(target))
                    s.CopyTo(f);
                Log($"手册导出成功：{target}（{new FileInfo(target).Length} 字节，资源名 {res}）");
            }
            catch (Exception ex) { Log("手册导出失败: " + ex); }
            Shutdown();
            return;
        }

        if (e.Args.Contains("--state-test"))
        {
            RunStateTest();
            return;
        }
        if (e.Args.Contains("--fmt-live-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() => RunLiveFormatTest(mw)),
                System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        var templateIndex = Array.IndexOf(e.Args, "--create-excel-template");
        if (templateIndex >= 0)
        {
            if (templateIndex + 1 < e.Args.Length && !e.Args[templateIndex + 1].StartsWith("--"))
            {
                try { Services.ExcelTemplateService.Create(e.Args[templateIndex + 1]); }
                catch (Exception ex) { Log("模板生成失败：" + ex); }
            }
            else Log("用法：--create-excel-template <目标.xlsx 路径>");
            Shutdown();
            return;
        }
        var fontFixIndex = Array.IndexOf(e.Args, "--normalize-imported-fonts");
        if (fontFixIndex >= 0)
        {
            var path = fontFixIndex + 1 < e.Args.Length && !e.Args[fontFixIndex + 1].StartsWith("--")
                ? e.Args[fontFixIndex + 1]
                : null;
            RunImportedFontNormalization(path);
            return;
        }
        var excelAuthIndex = Array.IndexOf(e.Args, "--excel-auth-test");
        if (excelAuthIndex >= 0)
        {
            var url = excelAuthIndex + 1 < e.Args.Length && !e.Args[excelAuthIndex + 1].StartsWith("--")
                ? e.Args[excelAuthIndex + 1]
                : "https://oyb8x9vrsv.feishu.cn/saipan/v2/api/image/img_v3_02105_8b3f4b46-5d66-4d33-9805-0665a40716fg";
            _ = RunExcelAuthTestAsync(url);
            return;
        }
        var excelTestIndex = Array.IndexOf(e.Args, "--excel-import-test");
        if (excelTestIndex >= 0)
        {
            if (excelTestIndex + 1 < e.Args.Length && !e.Args[excelTestIndex + 1].StartsWith("--"))
            {
                _ = RunExcelImportTestAsync(e.Args[excelTestIndex + 1]);
            }
            else
            {
                Log("用法：--excel-import-test <待导入.xlsx 路径>");
                Shutdown();
            }
            return;
        }
        var excelDemoIndex = Array.IndexOf(e.Args, "--demo-excel-import");
        if (excelDemoIndex >= 0 && excelDemoIndex + 1 < e.Args.Length)
        {
            _ = RunExcelPreviewDemoAsync(mw, e.Args[excelDemoIndex + 1]);
            return;
        }
        if (e.Args.Contains("--demo-settings"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() => mw.OpenSettings()),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：分类重命名/清除（在数据库副本上跑，不动真实数据）
        if (e.Args.Contains("--cat-test"))
        {
            try
            {
                var src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ChatSnippet", "cards.db");
                var tmp = Path.Combine(Path.GetTempPath(), "chatsnippet_cat_test.db");
                File.Copy(src, tmp, true);
                var store = new CardStore(tmp, seedIfEmpty: false);
                var lines = new List<string>();
                void Check(string name, bool ok, string detail) => lines.Add($"[{name}] {(ok ? "PASS" : "FAIL")} {detail}");

                var pick = store.Cards.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Cat1));
                if (pick == null)
                {
                    lines.Add("[分类] SKIP 数据库里没有带一级分类的卡片");
                }
                else
                {
                    var old1 = pick.Cat1;
                    var new1 = old1 + "_重命名测试";
                    var expect = store.Cards.Count(c => c.Cat1 == old1);
                    var n = store.RenameCategory(old1, "", "", 1, new1);
                    var after = store.Cards.Count(c => c.Cat1 == new1);
                    Check("一级重命名", n == expect && after == expect && store.Cards.All(c => c.Cat1 != old1),
                        $"{old1} → {new1}，影响 {n} 张（期望 {expect}）");

                    // 改到同名分类即合并
                    var other = store.Cards.Select(c => c.Cat1).Where(s => !string.IsNullOrWhiteSpace(s) && s != new1).Distinct().FirstOrDefault();
                    if (other != null)
                    {
                        var mergeCount = store.Cards.Count(c => c.Cat1 == new1);
                        store.RenameCategory(new1, "", "", 1, other);
                        var merged = store.Cards.Count(c => c.Cat1 == other);
                        Check("重命名合并", merged >= mergeCount, $"并入 {other} 后共 {merged} 张");
                    }

                    // 清除一级分类：卡片不删，落到未分类
                    var totalBefore = store.Cards.Count;
                    var victim = store.Cards.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Cat1))?.Cat1;
                    if (victim != null)
                    {
                        var vCount = store.Cards.Count(c => c.Cat1 == victim);
                        var cleared = store.ClearCategory(victim, "", "", 1);
                        Check("清除一级分类", cleared == vCount && store.Cards.Count == totalBefore
                                              && store.Cards.All(c => c.Cat1 != victim),
                            $"{victim} 下 {vCount} 张移入未分类，总数仍为 {store.Cards.Count}");
                    }

                    // 二级分类重命名 + 清除
                    var lvl2 = store.Cards.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Cat2));
                    if (lvl2 != null)
                    {
                        var (c1, c2) = (lvl2.Cat1, lvl2.Cat2);
                        var n2 = store.RenameCategory(c1, c2, "", 2, c2 + "_二级测试");
                        Check("二级重命名", n2 > 0 && store.Cards.Any(c => c.Cat1 == c1 && c.Cat2 == c2 + "_二级测试"),
                            $"{c1}/{c2} 影响 {n2} 张");
                        var n3 = store.ClearCategory(c1, c2 + "_二级测试", "", 2);
                        Check("清除二级分类", n3 == n2 && store.Cards.All(c => !(c.Cat1 == c1 && c.Cat2 == c2 + "_二级测试")),
                            $"清空 {n3} 张的二级分类");
                    }
                }
                File.WriteAllLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ChatSnippet", "cat_test.txt"), lines.Append("CAT-TEST-DONE"));
                try { File.Delete(tmp); } catch { }
            }
            catch (Exception ex)
            {
                Log("分类诊断失败: " + ex);
            }
            Current.Shutdown();
            return;
        }

        // 诊断：分类右键菜单能否定位到节点、菜单项是否按级别启用
        if (e.Args.Contains("--cat-menu-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    lines.Add(panel?.DemoOpenCategoryMenu() ?? "FAIL 面板未创建");
                    await Task.Delay(400);
                    lines.Add($"菜单项：{string.Join(" / ", new[] { "在此分类下新建卡片", "重命名分类", "清除该分类" })}");
                }
                catch (Exception ex) { lines.Add("FAIL " + ex.Message); }
                finally
                {
                    File.WriteAllLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "cat_menu_test.txt"), lines.Append("CAT-MENU-TEST-DONE"));
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：往 CHATSNIPPET_DB 指向的空库写入几张用于截图的演示卡（不碰真实数据）
        if (e.Args.Contains("--promo-seed"))
        {
            try
            {
                var dbEnv = Environment.GetEnvironmentVariable("CHATSNIPPET_DB");
                if (string.IsNullOrWhiteSpace(dbEnv))
                {
                    Log("promo-seed 需要先设置 CHATSNIPPET_DB 指向临时库");
                }
                else
                {
                    var store = new CardStore(dbEnv, seedIfEmpty: false);
                    foreach (var old in store.Cards.ToList()) store.Delete(old.Id);
                    PromoSeedCards(store);
                    Log($"promo-seed 完成，共 {store.Cards.Count} 张");
                }
            }
            catch (Exception ex) { Log("promo-seed 失败: " + ex); }
            Current.Shutdown();
            return;
        }

        // 诊断：开机自启开关的读写（开启→校验注册表→关闭→校验删除），结束后恢复关闭状态
        if (e.Args.Contains("--autostart-test"))
        {
            var lines = new List<string>();
            void Check(string name, bool ok, string detail) =>
                lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}  —  {detail}");
            try
            {
                var before = Services.AutoStartService.IsEnabled;
                Check("初始状态可读", true, $"开启={before} 命令={Services.AutoStartService.CurrentCommand() ?? "无"}");

                var on = Services.AutoStartService.SetEnabled(true, out var err1);
                var cmd = Services.AutoStartService.CurrentCommand();
                Check("开启自启", on && !string.IsNullOrWhiteSpace(cmd), $"写入={cmd} 错误={err1}");
                Check("启动命令指向当前 exe", Services.AutoStartService.PointsToCurrent,
                    $"当前 exe={Services.AutoStartService.ExecutablePath}");
                Check("命令带引号", cmd != null && cmd.StartsWith('"') && cmd.EndsWith('"'), $"命令={cmd}");

                var off = Services.AutoStartService.SetEnabled(false, out var err2);
                Check("关闭自启", off && !Services.AutoStartService.IsEnabled,
                    $"关闭后命令={Services.AutoStartService.CurrentCommand() ?? "无"} 错误={err2}");
                Check("恢复为初始状态", Services.AutoStartService.IsEnabled == before, $"当前开启={Services.AutoStartService.IsEnabled}");
            }
            catch (Exception ex)
            {
                lines.Add("FAIL  自测异常: " + ex);
            }
            var outPath = Path.Combine(Path.GetDirectoryName(LogPath)!, "autostart_test.txt");
            File.WriteAllText(outPath, string.Join("\n", lines) + "\n");
            Log("开机自启自测完成: " + string.Join(" / ", lines.Select(l => l[..4])));
            Current.Shutdown();
            return;
        }

        // 演示：设置页开机自启开关的真实点击（开关→写注册表→截图→关回去）
        if (e.Args.Contains("--demo-settings-autostart"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                var wasEnabled = Services.AutoStartService.IsEnabled;
                try
                {
                    Services.AutoStartService.SetEnabled(false, out _);
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    await Task.Delay(700);
                    var toggle = FindChild<System.Windows.Controls.Primitives.ToggleButton>(win);
                    lines.Add(toggle == null
                        ? "FAIL  未找到自启开关"
                        : $"PASS  找到自启开关，初始 IsChecked={toggle.IsChecked}");

                    void ClickSwitch()
                    {
                        var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle!);
                        ((System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(
                            System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
                        toggle!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    }

                    if (toggle != null)
                    {
                        ClickSwitch();
                        await Task.Delay(600);
                        lines.Add($"{(toggle.IsChecked == true ? "PASS" : "FAIL")}  点击后开关状态={toggle.IsChecked}");
                        lines.Add($"{(Services.AutoStartService.IsEnabled ? "PASS" : "FAIL")}  注册表已写入：{Services.AutoStartService.CurrentCommand() ?? "无"}");
                        lines.Add($"{(Services.AutoStartService.PointsToCurrent ? "PASS" : "FAIL")}  启动项指向当前 exe");
                        CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_autostart_on.png"));

                        ClickSwitch();
                        await Task.Delay(500);
                        lines.Add($"{(toggle.IsChecked == false ? "PASS" : "FAIL")}  再点一次开关状态={toggle.IsChecked}");
                        lines.Add($"{(Services.AutoStartService.IsEnabled ? "FAIL" : "PASS")}  注册表已清除：{Services.AutoStartService.CurrentCommand() ?? "无"}");
                    }
                    lines.Add($"{(Services.AutoStartService.IsEnabled == wasEnabled ? "PASS" : "FAIL")}  已恢复初始状态（原={wasEnabled}）");
                }
                catch (Exception ex) { lines.Add("FAIL  异常: " + ex); }
                finally
                {
                    var outPath = Path.Combine(Path.GetDirectoryName(LogPath)!, "autostart_ui_test.txt");
                    File.WriteAllText(outPath, string.Join("\n", lines) + "\n");
                    Log("自启开关界面自测: " + string.Join(" / ", lines.Select(l => l[..4])));
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-通用页（含「启动」分组），输出 shot_settings_general.png
        if (e.Args.Contains("--demo-settings-startup"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    await Task.Delay(800);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_general.png"));
                }
                catch (Exception ex) { Log("设置页截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-数据页，输出 shot_settings_data.png
        // 演示：设置-数据页滚到「飞书图片认证」卡片，输出 shot_settings_auth.png
        if (e.Args.Contains("--demo-settings-auth"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    win.OpenConnectorPage();
                    await Task.Delay(700);
                    win.ScrollToCookieCard();
                    await Task.Delay(900);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_auth.png"));
                }
                catch (Exception ex) { Log("飞书认证截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-连接器页滚到「多维表格同步」卡片，输出 shot_settings_sync.png
        if (e.Args.Contains("--demo-settings-sync"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true, Height = 1000 };
                    win.Show();
                    win.OpenConnectorPage();
                    await Task.Delay(700);
                    win.ScrollToSyncCard();
                    await Task.Delay(900);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_sync.png"));
                }
                catch (Exception ex) { Log("多维表格同步截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--bitable-sync-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-bitable-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    report.AppendLine($"appId={settings.FeishuAppId} app={settings.FeishuBitableAppToken} 正式表={settings.FeishuBitableTableId} 待校验表={settings.FeishuBitablePendingTableId}");
                    var test = await Services.FeishuBitable.TestAsync(settings);
                    report.AppendLine("连接测试: " + (test.Ok ? "OK" : test.Error));

                    // 第一轮：拉差量但不落地（相当于打开预览窗口），再全量应用到本地
                    var (changes, scanned, ferr) = await Services.FeishuBitable.FetchAsync(settings, store);
                    report.AppendLine($"预览: 正式表 {scanned} 条，待同步 {changes.Count} 条" + (ferr.Length > 0 ? "，错误 " + ferr : ""));
                    foreach (var ch in changes.Take(8)) report.AppendLine($"   · [{ch.KindText}] {ch.Title}（{ch.DateText}）");
                    var (c1, u1, d1) = Services.FeishuBitable.Apply(store, changes);
                    report.AppendLine($"落地: 新增 {c1}、更新 {u1}、删除 {d1}，库内 {store.Cards.Count} 张");
                    var imgCards = store.Cards.Where(c => c.Blocks != null && c.Blocks.Any(b => b.Type == "img")).ToList();
                    report.AppendLine($"带图的卡: {imgCards.Count} 张" + (Services.FeishuBitable.LastImageWarning.Length > 0 ? "，下载警告: " + Services.FeishuBitable.LastImageWarning : ""));
                    foreach (var c in imgCards.Take(6))
                    {
                        var first = c.Blocks.First(b => b.Type == "img").Src ?? "";
                        report.AppendLine($"   · 图卡「{c.Title}」图块 {c.Blocks.Count(b => b.Type == "img")} 个，首张 {first.Substring(0, Math.Min(60, first.Length))}");
                    }

                    // 第二轮：本地造一张卡，走编辑器「上传」那条路（单卡提交待校验）
                    // 正文按「文字-图-文字」排，验证上传再拉回来时图还在中间，不会堆到末尾
                    var orderImg = MakeTestImageFile("order-test.png", 320, 200, "顺序自测图");
                    var draftBlocks = new List<ContentBlock>
                    {
                        new() { Type = "text", Content = "这条来自速卡本地，验证上传方向。" }
                    };
                    draftBlocks.Add(new ContentBlock { Type = "img", Src = orderImg });
                    draftBlocks.Add(new ContentBlock { Type = "text", Content = "图后面还有一段字。" });
                    var draft = new Card
                    {
                        Title = "上传自测卡片",
                        Cat1 = "自测",
                        KeywordsRaw = "upload test",
                        PlainText = "这条来自速卡本地，验证编辑界面「上传」按钮那条路。",
                        UpdatedAt = DateTime.Now,
                        Blocks = draftBlocks
                    };
                    report.AppendLine("自测图: " + orderImg + " 存在=" + File.Exists(orderImg));
                    store.Save(draft);
                    var (upOk, upMsg) = await Services.FeishuBitable.UploadCardAsync(settings, store, draft);
                    report.AppendLine("单卡上传: " + (upOk ? "OK " + upMsg : "失败 " + upMsg));

                    // 第三轮：模拟人工校验通过——把待校验那条按原样写进正式表，再拉一次，验证本地卡被「晋升」
                    var waiting = store.Cards.FirstOrDefault(c => c.Uid == draft.Uid && !string.IsNullOrWhiteSpace(c.PendingRecordId));
                    if (waiting != null)
                    {
                        var (tok, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                        var (promotedId, perr) = await Services.FeishuBitable.CreateRecordAsync(settings.FeishuBitableAppToken, settings.FeishuBitableTableId, tok, waiting, "正常");
                        report.AppendLine($"模拟人工通过（写入正式表）: {(promotedId.Length > 0 ? promotedId : perr)}");
                        waiting.UpdatedAt = waiting.UpdatedAt.AddMinutes(-5); // 让正式表那条看起来更新
                        var (changes3, scanned3, _) = await Services.FeishuBitable.FetchAsync(settings, store);
                        var (c3, u3, d3) = Services.FeishuBitable.Apply(store, changes3);
                        report.AppendLine($"第三次预览 {changes3.Count} 条（正式表 {scanned3}）：新增 {c3}、更新 {u3}、删除 {d3}");
                        report.AppendLine($"晋升后：正式={waiting.SourceId} 待校验={(waiting.PendingRecordId.Length == 0 ? "已清空" : waiting.PendingRecordId)}");
                        report.AppendLine("图片告警=" + (Services.FeishuBitable.LastImageWarning.Length == 0 ? "(无)" : Services.FeishuBitable.LastImageWarning));
                        var back = store.Cards.FirstOrDefault(c => c.Uid == draft.Uid);
                        if (back != null)
                            report.AppendLine("回读顺序: " + string.Join(" / ", back.Blocks.Select(b => b.Type switch
                            {
                                "img" => "img" + (string.IsNullOrEmpty(b.Src) ? "(空)" : ""),
                                _ => "text"
                            })) + "  图落盘=" + (back.Blocks.Any(b => b.Type == "img" && !string.IsNullOrEmpty(b.Src)) ? "是" : "否"));
                        // 自测写进正式表的那行收尾：置「已删除」，别在正式表里留测试数据
                        if (promotedId.Length > 0)
                        {
                            var (delOk, delErr) = await Services.FeishuBitable.UpdateRecordAsync(
                                settings.FeishuBitableAppToken.Trim(), settings.FeishuBitableTableId.Trim(), tok, promotedId, draft, "已删除");
                            report.AppendLine("清理(正式表置已删除): " + (delOk ? "OK" : delErr));
                        }
                    }
                    report.AppendLine($"库内卡片数={store.Cards.Count}");
                    foreach (var c in store.Cards.Take(5)) report.AppendLine($" - {c.Title} | {c.Cat1}/{c.Cat2} | 码={c.Uid} | 正式={c.SourceId} | 待校验={c.PendingRecordId} | {c.PlainText.Length}字");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-sync-test.txt"), report.ToString());
                    Log("bitable-sync-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：完整生命周期（新卡上传 → 人工通过 → 同步 → 本地改 → 待更新 → 人工覆盖 → 同步 → 人工删除 → 同步）
        if (e.Args.Contains("--bitable-lifecycle-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                var stepNames = new List<string>();
                var failures = new List<string>();
                void Check(string name, bool ok, string extra = "")
                {
                    var line = $"{(ok ? "PASS" : "FAIL")} {name}{(extra.Length > 0 ? "：" + extra : "")}";
                    stepNames.Add(line);
                    if (!ok) failures.Add(name);
                }
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-lifecycle-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var (tok, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    if (tok.Length == 0) throw new InvalidOperationException("取令牌失败：" + terr);
                    var official = settings.FeishuBitableTableId.Trim();
                    var pending = settings.FeishuBitablePendingTableId.Trim();
                    var stamp = DateTime.Now.ToString("HHmmss");
                    var title = "生命周期自测-" + stamp;

                    // 1) 本地新卡（文字 / 图 / 文字），点「上传」
                    var img = MakeTestImageFile("lifecycle-" + stamp + ".png", 320, 200, "生命周期自测图");
                    var card = new Card
                    {
                        Title = title,
                        Cat1 = "自测",
                        KeywordsRaw = "lifecycle",
                        PlainText = "生命周期自测：第一版正文。",
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock>
                        {
                            new() { Type = "text", Content = "第一版：图上面这段字。" },
                            new() { Type = "img", Src = img },
                            new() { Type = "text", Content = "第一版：图下面这段字。" }
                        }
                    };
                    store.Save(card);
                    var (up1, msg1) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    Check("① 新卡上传到待校验表", up1, msg1.Length > 40 ? msg1.Substring(0, 40) + "…" : msg1);

                    // 2) 待校验表里应该有这条，状态「待校验」
                    var (pRows1, pErr1) = await Services.FeishuBitable.ListAsync(settings, tok, pending);
                    var mine1 = pRows1.Where(r => Services.FeishuBitable.FieldText(r.Fields, "卡片码") == card.Uid).ToList();
                    Check("② 待校验表写入成功", pErr1.Length == 0 && mine1.Count == 1,
                        pErr1.Length > 0 ? pErr1 : $"同码行数={mine1.Count} 状态={Services.FeishuBitable.StateOf(mine1.FirstOrDefault().Fields)}");

                    // 3) 模拟人工：整行复制进正式表，状态改「正常」
                    var (recId, cerr) = await Services.FeishuBitable.CreateRecordAsync(settings.FeishuBitableAppToken, official, tok, card, "正常");
                    Check("③ 人工通过（进正式表）", recId.Length > 0, recId.Length > 0 ? recId : cerr);

                    // 4) 同步：本地这张应被「晋升」（挂上正式 record、清掉待校验标记、图还在原位）
                    var (ch4, _, err4) = await Services.FeishuBitable.FetchAsync(settings, store);
                    Services.FeishuBitable.Apply(store, ch4);
                    var local = store.Cards.FirstOrDefault(c => c.Uid == card.Uid);
                    var raised = local != null && local.SourceId.StartsWith("rec") && local.PendingRecordId.Length == 0;
                    Check("④ 同步后本地卡晋升", raised,
                        local == null ? "本地找不到这张卡" :
                        $"正式={local.SourceId} 待校验={(local.PendingRecordId.Length == 0 ? "已清空" : local.PendingRecordId)} 错误={(err4.Length > 0 ? err4 : "无")}");
                    var orderOk = local != null && local.Blocks.Count == 3
                        && local.Blocks[0].Type == "text" && local.Blocks[1].Type == "img" && local.Blocks[2].Type == "text"
                        && !string.IsNullOrEmpty(local.Blocks[1].Src);
                    Check("⑤ 回读顺序与图片落盘", orderOk,
                        local == null ? "无卡" : string.Join(" / ", local.Blocks.Select(b => b.Type + (b.Type == "img" && string.IsNullOrEmpty(b.Src) ? "(空)" : ""))));

                    // 5) 本地改内容（时间回拨 5 分钟，模拟「早就改好了」），再点「上传」→ 应是「待更新」且复用同一行
                    var sourceId = local?.SourceId ?? "";
                    var edited = store.Cards.First(c => c.Uid == card.Uid);
                    edited.Title = title + "-改";
                    edited.PlainText = "生命周期自测：第二版正文。";
                    edited.Blocks = new List<ContentBlock>
                    {
                        new() { Type = "text", Content = "第二版：改过的这段字。" },
                        new() { Type = "img", Src = img },
                        new() { Type = "text", Content = "第二版：图下面这段字。" }
                    };
                    edited.UpdatedAt = DateTime.Now.AddMinutes(-5);
                    store.Save(edited);
                    var (up2, msg2) = await Services.FeishuBitable.UploadCardAsync(settings, store, edited);
                    var (pRows2, _) = await Services.FeishuBitable.ListAsync(settings, tok, pending);
                    var mine2 = pRows2.Where(r => Services.FeishuBitable.FieldText(r.Fields, "卡片码") == card.Uid).ToList();
                    var state2 = mine2.Count > 0 ? Services.FeishuBitable.StateOf(mine2[0].Fields) : "";
                    Check("⑥ 改过的卡交「待更新」并复用同一行", up2 && mine2.Count == 1 && state2 == "待更新",
                        $"上传={(up2 ? "OK" : msg2)} 同码行数={mine2.Count} 状态={state2}");

                    // 6) 模拟人工：用待校验这条的内容覆盖正式表那一条（状态保持「正常」，时间给当前）
                    var tableSide = store.Cards.First(c => c.Uid == card.Uid);
                    tableSide.UpdatedAt = DateTime.Now;
                    var (uOk, uErr) = await Services.FeishuBitable.UpdateRecordAsync(settings.FeishuBitableAppToken, official, tok, sourceId, tableSide, "正常");
                    Check("⑦ 人工覆盖正式表同一行", uOk, uOk ? "OK" : uErr);

                    // 7) 同步：本地应拿到第二版内容，且正式 record 不变
                    var (ch7, _, err7) = await Services.FeishuBitable.FetchAsync(settings, store);
                    Services.FeishuBitable.Apply(store, ch7);
                    var afterEdit = store.Cards.FirstOrDefault(c => c.Uid == card.Uid);
                    var updated = afterEdit != null && afterEdit.PlainText.Contains("第二版") && afterEdit.SourceId == sourceId;
                    Check("⑧ 同步回读第二版", updated,
                        afterEdit == null ? "本地找不到这张卡" : $"正式={afterEdit.SourceId} 正文={afterEdit.PlainText} 错误={(err7.Length > 0 ? err7 : "无")}");

                    // 8) 模拟人工：正式表这行状态改「已删除」
                    var (dOk, dErr) = await Services.FeishuBitable.UpdateRecordAsync(settings.FeishuBitableAppToken, official, tok, sourceId, tableSide, "已删除");
                    var (ch9, _, err9) = await Services.FeishuBitable.FetchAsync(settings, store);
                    var (c9, u9, del9) = Services.FeishuBitable.Apply(store, ch9);
                    var gone = store.Cards.All(c => c.Uid != card.Uid);
                    Check("⑨ 正式表置已删除后本地卡消失", dOk && gone,
                        $"删除变更={del9} 库里还有={(gone ? "无" : "有")} 错误={(err9.Length > 0 ? err9 : "无")}");

                    // 收尾：待校验表那行置「已退回」，别留在待校验里
                    var (pRows3, _) = await Services.FeishuBitable.ListAsync(settings, tok, pending);
                    var reverted = 0;
                    foreach (var row in pRows3.Where(r => Services.FeishuBitable.FieldText(r.Fields, "卡片码") == card.Uid))
                    {
                        var (rOk, _) = await Services.FeishuBitable.SetRecordStateAsync(
                            settings.FeishuBitableAppToken.Trim(), pending, tok, row.Id, "已退回");
                        if (rOk) reverted++;
                    }
                    report.AppendLine($"收尾：待校验表置已退回 {reverted} 行");
                    report.AppendLine("== 步骤 ==");
                    foreach (var s in stepNames) report.AppendLine(s);
                    report.AppendLine(failures.Count == 0 ? "LIFECYCLE-TEST-PASS" : "LIFECYCLE-TEST-FAIL（" + string.Join("、", failures) + "）");
                    report.AppendLine($"库内剩余卡片数={store.Cards.Count}｜卡片码={card.Uid}｜正式={sourceId}");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-lifecycle-test.txt"), report.ToString());
                    Log("bitable-lifecycle-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：正文 JSON + 图片附件（写进待校验表再回读，跑完把记录置「已退回」）
        if (e.Args.Contains("--bitable-rich-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-rich-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var imgPath = MakeTestImageFile("rich-test.png", 320, 200, "富文本图片自测");
                    report.AppendLine("图片源(自造): " + imgPath + " 大小=" + new FileInfo(imgPath).Length);

                    var test = await Services.FeishuBitable.TestAsync(settings);
                    report.AppendLine("连接测试: " + (test.Ok ? "OK" : test.Error) + (test.Note.Length > 0 ? " | " + test.Note : ""));

                    var card = new Card
                    {
                        Title = "JSON 正文自测",
                        Cat1 = "自测",
                        KeywordsRaw = "json rich test",
                        PlainText = "第一段：正文走 JSON。\n第二段：包含链接与图片。",
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock>
                        {
                            new() { Type = "text", Content = "第一段：正文走 JSON。" },
                            new() { Type = "hyperlink", Text = "飞书开放平台", Url = "https://open.feishu.cn" },
                            new() { Type = "text", Content = "第二段：包含链接与图片。" }
                        }
                    };
                    if (File.Exists(imgPath)) card.Blocks.Add(new ContentBlock { Type = "img", Src = imgPath });
                    store.Save(card);

                    var (ok, msg) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("上传: " + (ok ? "OK " : "失败 ") + msg);
                    report.AppendLine("图片上传数=" + Services.FeishuBitable.LastImageUploaded
                                      + " 警告=" + Services.FeishuBitable.LastImageWarning);

                    var (token, _) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    var pendingTable = settings.FeishuBitablePendingTableId.Trim();
                    var (rows, rerr) = await Services.FeishuBitable.ListAsync(settings, token, pendingTable);
                    report.AppendLine("待校验表共 " + rows.Count + " 条 " + rerr);
                    var hit = rows.Where(r => r.Id == card.PendingRecordId).ToList();
                    if (hit.Count > 0)
                    {
                        var f = hit[0].Fields;
                        var json = f.TryGetProperty("正文", out var j)
                            ? (j.ValueKind == System.Text.Json.JsonValueKind.Array
                                ? string.Concat(j.EnumerateArray().Select(x => x.TryGetProperty("text", out var tx) ? tx.GetString() : ""))
                                : j.ToString())
                            : "";
                        report.AppendLine("正文列(JSON) 长度=" + json.Length);
                        report.AppendLine("正文列: " + (json.Length > 420 ? json.Substring(0, 420) + "…" : json));
                        var parsed = Services.FeishuCardJson.Parse(json);
                        report.AppendLine("回读块数=" + parsed.Blocks.Count + " → " + string.Join(" / ",
                            parsed.Blocks.Select(b =>
                            {
                                var s = b.Content ?? b.Text ?? b.Src ?? "";
                                return b.Type + ":" + (s.Length > 24 ? s.Substring(0, 24) : s);
                            })));
                        var imgsText = f.TryGetProperty("图片", out var imgs) ? imgs.ToString() : "";
                        report.AppendLine("图片字段: " + (imgsText.Length == 0 ? "空" : imgsText.Substring(0, Math.Min(400, imgsText.Length))));

                        card.Uid = "SK-TESTRICH-DEL";
                        var (cok, cerr) = await Services.FeishuBitable.UpdateRecordAsync(settings.FeishuBitableAppToken.Trim(),
                            pendingTable, token, card.PendingRecordId, card, "已退回");
                        report.AppendLine("清理(置已退回): " + (cok ? "OK" : cerr));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-rich-test.txt"), report.ToString());
                    Log("bitable-rich-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：作者签名端到端（本地落库 → 两张表补「作者」列 → 待校验表写入 → 回读）
        if (e.Args.Contains("--signature-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    string FieldText(System.Text.Json.JsonElement fields, string name)
                    {
                        if (!fields.TryGetProperty(name, out var v)) return "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.String) return v.GetString() ?? "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Array)
                            return string.Concat(v.EnumerateArray().Select(x =>
                                x.ValueKind == System.Text.Json.JsonValueKind.Object && x.TryGetProperty("text", out var t)
                                    ? t.GetString() : ""));
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Object && v.TryGetProperty("text", out var o))
                            return o.GetString() ?? "";
                        return v.ToString();
                    }

                    var settings = Services.AppSettings.Load();
                    report.AppendLine($"签名默认值 = {settings.SignatureOrDefault()}（设置里填的是「{settings.AuthorSignature}」）");

                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-sign-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var signature = "示例用户（签名自测）";
                    var card = new Card
                    {
                        Title = "签名自测 " + DateTime.Now.ToString("HHmmss"),
                        Cat1 = "自测",
                        KeywordsRaw = "author signature test",
                        PlainText = "作者签名自测正文",
                        Author = signature,
                        AuthorAt = DateTime.Now,
                        Blocks = new List<ContentBlock> { new() { Type = "text", Content = "作者签名自测正文" } }
                    };
                    store.Save(card);
                    var back = store.Cards.First(c => c.Id == card.Id);
                    report.AppendLine($"① 本地落库回读：作者={back.Author} 时间={back.AuthorAt:yyyy-MM-dd HH:mm} 标签={back.AuthorTag}");

                    if (!settings.FeishuConnected || settings.FeishuBitablePendingTableId.Trim().Length == 0)
                    {
                        report.AppendLine("② 飞书未配置完整，在线部分跳过");
                    }
                    else
                    {
                        var (token, tokenError) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                        report.AppendLine("② 令牌：" + (token.Length > 0 ? "OK" : tokenError));
                        if (token.Length > 0)
                        {
                            var official = await Services.FeishuBitable.EnsureColumnsAsync(settings, token,
                                settings.FeishuBitableTableId.Trim(), Services.FeishuBitable.OfficialStates);
                            report.AppendLine($"③ 正式表补列：{string.Join("、", official.Created)} 错误={official.Error} 无权限={official.NoPermission}");
                            var pending = await Services.FeishuBitable.EnsureColumnsAsync(settings, token,
                                settings.FeishuBitablePendingTableId.Trim(), Services.FeishuBitable.PendingStates);
                            report.AppendLine($"④ 待校验表补列：{string.Join("、", pending.Created)} 错误={pending.Error} 无权限={pending.NoPermission}");

                            var (ok, message) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                            report.AppendLine($"⑤ 上传待校验表：{ok} {message} 记录号={card.PendingRecordId}");

                            var (rows, listError) = await Services.FeishuBitable.ListAsync(settings, token, settings.FeishuBitablePendingTableId.Trim());
                            if (listError.Length > 0) report.AppendLine("⑥ 回读失败：" + listError);
                            else
                            {
                                var hit = rows.FirstOrDefault(r => FieldText(r.Fields, "卡片码").Trim() == card.Uid);
                                report.AppendLine(hit.Fields.ValueKind == System.Text.Json.JsonValueKind.Undefined
                                    ? "⑥ 回读：没找到这张卡的记录"
                                    : $"⑥ 回读作者 = {FieldText(hit.Fields, "作者")}（期望 {signature}）");
                            }
                        }
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "signature-test.txt"), report.ToString());
                    Log("signature-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--rich-roundtrip-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-rich-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var assets = Path.Combine(dir, "assets");
                    var assets2 = assets;   // 二次上传复用同一个 assets：比的是结构，不是临时目录名

                    // 造三张小图（不同颜色 + 序号），用来模拟「在不同文字之间插多张图」
                    string MakePng(string label, System.Windows.Media.Color color, int w, int h)
                    {
                        var visual = new System.Windows.Media.DrawingVisual();
                        using (var dc = visual.RenderOpen())
                        {
                            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(color), null, new System.Windows.Rect(0, 0, w, h));
                            var ft = new System.Windows.Media.FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                                System.Windows.FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), 22,
                                System.Windows.Media.Brushes.White, 1.0);
                            dc.DrawText(ft, new System.Windows.Point((w - ft.Width) / 2, (h - ft.Height) / 2));
                        }
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(visual);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        var path = Path.Combine(dir, label + ".png");
                        using (var fs = File.Create(path)) enc.Save(fs);
                        return path;
                    }

                    var img1 = MakePng("图一", System.Windows.Media.Color.FromRgb(0x6A, 0x3C, 0xE8), 220, 90);
                    var img2 = MakePng("图二", System.Windows.Media.Color.FromRgb(0x1F, 0x9E, 0x6E), 180, 120);
                    var img3 = MakePng("图三", System.Windows.Media.Color.FromRgb(0xE0, 0x6C, 0x2C), 300, 80);

                    System.Windows.Controls.Image Pic(string p, double w, double h)
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(p, UriKind.Absolute);
                        bmp.EndInit();
                        bmp.Freeze();
                        return new System.Windows.Controls.Image { Source = bmp, Width = w, Height = h, Stretch = System.Windows.Media.Stretch.Uniform };
                    }

                    // ① 造一张「各种格式都有、且在不同文字之间夹了多张图」的富文本
                    var doc = new System.Windows.Documents.FlowDocument
                    {
                        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
                        FontSize = 13,
                        PagePadding = new System.Windows.Thickness(0),
                        LineHeight = 22
                    };

                    doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("富文本往返自测：标题"))
                    {
                        FontSize = 18,
                        FontWeight = System.Windows.FontWeights.Bold,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6A, 0x3C, 0xE8)),
                        Margin = new System.Windows.Thickness(0, 0, 0, 8)
                    });

                    var mixed = new System.Windows.Documents.Paragraph { Margin = new System.Windows.Thickness(0, 0, 0, 6) };
                    mixed.Inlines.Add(new System.Windows.Documents.Run("普通文字 "));
                    mixed.Inlines.Add(new System.Windows.Documents.Run("加粗") { FontWeight = System.Windows.FontWeights.Bold });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" 斜体") { FontStyle = System.Windows.FontStyles.Italic });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" 下划线") { TextDecorations = System.Windows.TextDecorations.Underline });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" 删除线") { TextDecorations = System.Windows.TextDecorations.Strikethrough });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" 红字") { Foreground = System.Windows.Media.Brushes.Red });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" 黄底") { Background = System.Windows.Media.Brushes.Yellow });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" code(42)") { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 14 });
                    mixed.Inlines.Add(new System.Windows.Documents.Run(" "));
                    mixed.Inlines.Add(new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("示例链接")) { NavigateUri = new Uri("https://github.com/langren34/ChatSnippet") });
                    doc.Blocks.Add(mixed);

                    var withPics = new System.Windows.Documents.Paragraph { Margin = new System.Windows.Thickness(0, 0, 0, 6) };
                    withPics.Inlines.Add(new System.Windows.Documents.Run("① 图一前面 "));
                    withPics.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Pic(img1, 220, 90)) { BaselineAlignment = System.Windows.BaselineAlignment.Center });
                    withPics.Inlines.Add(new System.Windows.Documents.Run(" 图一后面 "));
                    withPics.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Pic(img2, 180, 120)) { BaselineAlignment = System.Windows.BaselineAlignment.Center });
                    withPics.Inlines.Add(new System.Windows.Documents.Run(" 段末"));
                    doc.Blocks.Add(withPics);

                    doc.Blocks.Add(new System.Windows.Documents.BlockUIContainer(Pic(img3, 300, 80)));

                    var nums = new System.Windows.Documents.List
                    {
                        MarkerStyle = TextMarkerStyle.Decimal,
                        Margin = new System.Windows.Thickness(0, 0, 0, 6),
                        Padding = new System.Windows.Thickness(22, 0, 0, 0)
                    };
                    nums.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("有序第一条")) { Margin = new System.Windows.Thickness(0) }));
                    nums.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("有序第二条")) { Margin = new System.Windows.Thickness(0) }));
                    doc.Blocks.Add(nums);

                    var bullets = new System.Windows.Documents.List
                    {
                        MarkerStyle = TextMarkerStyle.Disc,
                        Margin = new System.Windows.Thickness(0, 0, 0, 6),
                        Padding = new System.Windows.Thickness(22, 0, 0, 0)
                    };
                    bullets.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("无序 A")) { Margin = new System.Windows.Thickness(0) }));
                    bullets.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("无序 B")) { Margin = new System.Windows.Thickness(0) }));
                    doc.Blocks.Add(bullets);

                    var twoLines = new System.Windows.Documents.Paragraph { Margin = new System.Windows.Thickness(0, 0, 0, 6) };
                    twoLines.Inlines.Add(new System.Windows.Documents.Run("换行第一行"));
                    twoLines.Inlines.Add(new System.Windows.Documents.LineBreak());
                    twoLines.Inlines.Add(new System.Windows.Documents.Run("换行第二行"));
                    doc.Blocks.Add(twoLines);

                    var card = new Card
                    {
                        Uid = "rich-" + DateTime.Now.ToString("HHmmss"),
                        Title = "富文本往返自测",
                        Cat1 = "自测",
                        KeywordsRaw = "rich roundtrip",
                        PlainText = Services.RichTextConverter.ToPlainText(doc),
                        RichXaml = Services.RichTextConverter.Serialize(doc)
                    };
                    report.AppendLine($"① 原始富文本：段落 {doc.Blocks.Count} 个，正文 {card.PlainText.Length} 字，包 {card.RichXaml.Length} 字符");

                    // ② 上传侧：富文本 → 正文JSON
                    var doc1 = Services.FeishuCardJson.Build(card, assets);
                    var json1 = Services.FeishuCardJson.Serialize(doc1);
                    report.AppendLine($"② 上传 JSON：v={doc1.v} type={doc1.type} rich={doc1.rich?.Count ?? 0} 段，blocks={doc1.blocks.Count}（图 {doc1.blocks.Count(b => b.t == "img")} 张），{json1.Length} 字符");
                    var pi = 0;
                    foreach (var para in doc1.rich ?? new List<Services.FeishuCardJson.JsonPara>())
                    {
                        var order = para.pieces == null ? "(无pieces)" : string.Join(" ", para.pieces.Select(x => x.k == "img" ? "[图]" : "「" + (x.run?.t ?? "") + "」"));
                        report.AppendLine($"   第{pi}段 list={para.list ?? "-"} runs={para.runs.Count} ims={para.ims} 顺序={order}");
                        pi++;
                    }
                    foreach (var run in (doc1.rich ?? new List<Services.FeishuCardJson.JsonPara>()).SelectMany(p => p.runs))
                    {
                        var flags = string.Concat(run.b ? "B" : "", run.i ? "I" : "", run.u ? "U" : "", run.s ? "S" : "");
                        report.AppendLine($"   run「{run.t}」{(flags.Length > 0 ? flags : "-")} sz={run.sz} fg={run.fg ?? "-"} bg={run.bg ?? "-"} ff={run.ff ?? "-"} link={run.link ?? "-"}");
                    }
                    var figBlocks = doc1.blocks.Where(b => b.t == "img").Select(b => $"p={b.p} {b.w}x{b.h} {b.name}").ToList();
                    report.AppendLine("   图片块：" + string.Join("｜", figBlocks));

                    // ③ 回读侧：JSON → 块（图片先占位，模拟附件落地后填本地路径）
                    var (blocks, plain) = Services.FeishuCardJson.ParseEx(json1, out var imgMeta);
                    foreach (var b in blocks.Where(b => b.Type == "img" && string.IsNullOrWhiteSpace(b.Src)))
                        if (!string.IsNullOrWhiteSpace(b.Name)) b.Src = Path.Combine(assets, b.Name);
                    report.AppendLine($"③ 回读块：{blocks.Count} 个（图 {blocks.Count(b => b.Type == "img")} 张，纯文本 {plain.Length} 字）");

                    var rebuilt = Services.FeishuCardJson.RebuildRich(json1, imgMeta);
                    report.AppendLine($"④ 重建富文本包：{(rebuilt == null ? "失败（null）" : rebuilt.Length + " 字符")}");
                    var backDoc = Services.RichTextConverter.Deserialize(rebuilt);
                    report.AppendLine("   重建文档段落 " + (backDoc?.Blocks.Count ?? -1) + " 个，正文=" +
                        (backDoc == null ? "-" : Services.RichTextConverter.ToPlainText(backDoc).Replace("\n", " / ")));

                    // ⑤ 再上传一次：结构必须和第一次完全一致（幂等），否则每同步一次就漂移一层
                    var card2 = new Card
                    {
                        Uid = card.Uid,
                        Title = card.Title,
                        Cat1 = card.Cat1,
                        KeywordsRaw = card.KeywordsRaw,
                        PlainText = plain,
                        RichXaml = rebuilt ?? ""
                    };
                    var doc2 = Services.FeishuCardJson.Build(card2, assets2);
                    var json2 = Services.FeishuCardJson.Serialize(doc2);
                    if (json1 == json2)
                        report.AppendLine("⑤ 二次上传 JSON 与首次完全一致：幂等 ✓");
                    else
                    {
                        report.AppendLine("⑤ 二次上传 JSON 与首次不一致：");
                        var n = Math.Min(json1.Length, json2.Length);
                        var at = 0;
                        while (at < n && json1[at] == json2[at]) at++;
                        report.AppendLine($"   首个差异位置 {at}");
                        report.AppendLine("   首次: " + json1.Substring(Math.Max(0, at - 90), Math.Min(220, json1.Length - Math.Max(0, at - 90))));
                        report.AppendLine("   二次: " + json2.Substring(Math.Max(0, at - 90), Math.Min(220, json2.Length - Math.Max(0, at - 90))));
                    }

                    // ⑥ 关键逐项核对（段落数 / 图的位置 / 样式）
                    string Order(Services.FeishuCardJson.JsonPara p)
                        => p.pieces == null ? "" : string.Join(",", p.pieces.Select(x => x.k));
                    var c1 = doc1.rich ?? new List<Services.FeishuCardJson.JsonPara>();
                    var c2 = doc2.rich ?? new List<Services.FeishuCardJson.JsonPara>();
                    report.AppendLine($"⑥ 段落数 首次={c1.Count} 二次={c2.Count} {(c1.Count == c2.Count ? "✓" : "✗")}");
                    for (var k = 0; k < Math.Min(c1.Count, c2.Count); k++)
                        if (Order(c1[k]) != Order(c2[k]))
                            report.AppendLine($"   第{k}段段内顺序不同：{Order(c1[k])} vs {Order(c2[k])}");
                    var styled = c1.SelectMany(p => p.runs).Count(r => r.b || r.i || r.u || r.s || r.sz > 0 || r.fg != null || r.bg != null || r.ff != null);
                    var runs = c1.Sum(p => p.runs.Count);
                    var imgs = c1.Sum(p => p.ims);
                    report.AppendLine($"   样式 run {styled}/{runs} 条带格式，段落内图 {imgs} 张，链接 {c1.SelectMany(p => p.runs).Count(r => !string.IsNullOrEmpty(r.link))} 个，列表段 {c1.Count(p => p.list != null)} 个");

                    // ⑦ 截图：重建后的文档长什么样
                    try
                    {
                        var viewer = new System.Windows.Controls.FlowDocumentScrollViewer
                        {
                            Document = backDoc,
                            Padding = new System.Windows.Thickness(0)
                        };
                        var win = new System.Windows.Window
                        {
                            Width = 780,
                            Height = 820,
                            WindowStyle = System.Windows.WindowStyle.None,
                            ShowInTaskbar = false,
                            Background = System.Windows.Media.Brushes.White,
                            Content = new System.Windows.Controls.Border { Padding = new System.Windows.Thickness(22), Child = viewer },
                            Left = -2200,
                            Top = 0
                        };
                        win.Show();
                        win.UpdateLayout();
                        var w = (int)Math.Max(1, win.ActualWidth);
                        var h = (int)Math.Max(1, win.ActualHeight);
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(win);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        var shot = Path.Combine(dir, "shot_rich.png");
                        using (var fs = File.Create(shot)) enc.Save(fs);
                        win.Close();
                        File.Copy(shot, Path.Combine(Directory.GetCurrentDirectory(), "shot_rich.png"), true);
                        report.AppendLine("⑦ 重建文档截图：shot_rich.png（" + w + "x" + h + "）");
                    }
                    catch (Exception ex) { report.AppendLine("⑦ 截图失败：" + ex.Message); }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "rich-roundtrip.txt"), report.ToString());
                    Log("rich-roundtrip-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：签名「记住」之后不再反复弹窗 + 设置页保存不擦掉记住的签名
        if (e.Args.Contains("--signature-memo-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                var original = "";
                try
                {
                    var settings = Services.AppSettings.Load();
                    original = settings.AuthorSignature;
                    settings.AuthorSignature = "示例用户（记住测试）";
                    settings.Save();
                    report.AppendLine("① 设置里写入签名：「" + settings.AuthorSignature + "」");

                    var card = new Card
                    {
                        Title = "签名记忆自测",
                        PlainText = "x",
                        Blocks = new List<ContentBlock> { new() { Type = "text", Content = "x" } }
                    };
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var ok = Views.CardSignature.Apply(null, card);
                    sw.Stop();
                    report.AppendLine($"② 已记住签名时保存卡片：ok={ok} 作者={card.Author} 耗时={sw.ElapsedMilliseconds}ms（弹窗会远大于 300ms）");
                    report.AppendLine("   结论：" + (ok && card.Author == "示例用户（记住测试）" && sw.ElapsedMilliseconds < 300
                        ? "直接按记住的名字签名，不再弹窗 ✓"
                        : "仍然弹了窗/名字不对 ✗"));

                    report.AppendLine("③ 设置页保存时的合并规则（AppSettings.MergeSignature）：");
                    report.AppendLine("   没动输入框（空/空）→「" + Services.AppSettings.MergeSignature("", "") + "」，期望磁盘值「示例用户（记住测试）」");
                    report.AppendLine("   原样没改（示例用户/示例用户）→「" + Services.AppSettings.MergeSignature("示例用户", "示例用户") + "」，期望磁盘值不被旧值覆盖");
                    report.AppendLine("   用户真改了（小周/示例用户）→「" + Services.AppSettings.MergeSignature("小周", "示例用户") + "」，期望「小周」");
                    report.AppendLine("   用户清空（空/示例用户）→「" + Services.AppSettings.MergeSignature("", "示例用户") + "」，期望空（真的清掉，下次保存再弹一次）");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    try
                    {
                        var s = Services.AppSettings.Load();
                        s.AuthorSignature = original;
                        s.Save();
                        report.AppendLine("④ 已还原设置里的签名：「" + original + "」");
                    }
                    catch { }
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "signature-memo.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：真上传到飞书待校验表，再按正式表的拉取链路拉回来，看格式和图片位置还在不在
        if (e.Args.Contains("--rich-sync-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-richsync-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);

                    string MakePng(string label, System.Windows.Media.Color color, int w, int h)
                    {
                        var visual = new System.Windows.Media.DrawingVisual();
                        using (var dc = visual.RenderOpen())
                        {
                            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(color), null, new System.Windows.Rect(0, 0, w, h));
                            var ft = new System.Windows.Media.FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                                System.Windows.FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), 22,
                                System.Windows.Media.Brushes.White, 1.0);
                            dc.DrawText(ft, new System.Windows.Point((w - ft.Width) / 2, (h - ft.Height) / 2));
                        }
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(visual);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        var p2 = Path.Combine(dir, label + ".png");
                        using (var fs = File.Create(p2)) enc.Save(fs);
                        return p2;
                    }

                    var png1 = MakePng("甲", System.Windows.Media.Color.FromRgb(0x6A, 0x3C, 0xE8), 200, 80);
                    var png2 = MakePng("乙", System.Windows.Media.Color.FromRgb(0x1F, 0x9E, 0x6E), 160, 110);

                    System.Windows.Controls.Image Pic(string p, double w, double h)
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(p, UriKind.Absolute);
                        bmp.EndInit();
                        bmp.Freeze();
                        return new System.Windows.Controls.Image { Source = bmp, Width = w, Height = h, Stretch = System.Windows.Media.Stretch.Uniform };
                    }

                    var doc = new System.Windows.Documents.FlowDocument
                    {
                        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
                        FontSize = 13,
                        PagePadding = new Thickness(0),
                        LineHeight = 22
                    };
                    doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("同步保真自测：小标题"))
                    {
                        FontSize = 17,
                        FontWeight = System.Windows.FontWeights.Bold,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6A, 0x3C, 0xE8)),
                        Margin = new Thickness(0, 0, 0, 8)
                    });
                    var line = new System.Windows.Documents.Paragraph { Margin = new Thickness(0, 0, 0, 6) };
                    line.Inlines.Add(new System.Windows.Documents.Run("前后都能对上的 "));
                    line.Inlines.Add(new System.Windows.Documents.Run("加粗") { FontWeight = System.Windows.FontWeights.Bold });
                    line.Inlines.Add(new System.Windows.Documents.Run(" 和 ") { });
                    line.Inlines.Add(new System.Windows.Documents.Run("红字") { Foreground = System.Windows.Media.Brushes.Red });
                    line.Inlines.Add(new System.Windows.Documents.Run(" 甲图前面 "));
                    line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Pic(png1, 200, 80)) { BaselineAlignment = System.Windows.BaselineAlignment.Center });
                    line.Inlines.Add(new System.Windows.Documents.Run(" 甲图后面 "));
                    line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Pic(png2, 160, 110)) { BaselineAlignment = System.Windows.BaselineAlignment.Center });
                    line.Inlines.Add(new System.Windows.Documents.Run(" 收尾 "));
                    line.Inlines.Add(new System.Windows.Documents.Run("代码体") { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 14 });
                    doc.Blocks.Add(line);
                    var list = new System.Windows.Documents.List
                    {
                        MarkerStyle = System.Windows.TextMarkerStyle.Decimal,
                        Margin = new Thickness(0, 0, 0, 6),
                        Padding = new Thickness(22, 0, 0, 0)
                    };
                    list.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("有序一")) { Margin = new Thickness(0) }));
                    list.ListItems.Add(new System.Windows.Documents.ListItem(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("有序二")) { Margin = new Thickness(0) }));
                    doc.Blocks.Add(list);

                    var card = new Card
                    {
                        Uid = Services.CardCode.New(),
                        Title = "同步保真自测 " + DateTime.Now.ToString("MMdd-HHmmss"),
                        Cat1 = "自测",
                        KeywordsRaw = "rich sync test",
                        PlainText = Services.RichTextConverter.ToPlainText(doc),
                        RichXaml = Services.RichTextConverter.Serialize(doc),
                        Author = settings.SignatureOrDefault(),
                        AuthorAt = DateTime.Now
                    };
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    store.Save(card);

                    if (!settings.FeishuConnected || settings.FeishuBitablePendingTableId.Trim().Length == 0)
                    {
                        report.AppendLine("飞书没配全（缺应用凭证或待校验表 table_id），在线部分跳过");
                    }
                    else
                    {
                        var (ok, message) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                        report.AppendLine($"① 上传待校验表：{ok} {message}");
                        if (ok)
                        {
                            // 只为走真实的拉取链路：把「正式表」临时指向待校验表（只改内存里的这份设置）
                            var pull = Services.AppSettings.Load();
                            pull.FeishuBitableTableId = settings.FeishuBitablePendingTableId.Trim();
                            var store2 = new CardStore(Path.Combine(dir, "pull.db"), seedIfEmpty: false);
                            var (items, scanned, error) = await Services.FeishuBitable.FetchAsync(pull, store2);
                            report.AppendLine($"② 拉取：扫了 {scanned} 行，{items.Count} 条变更，错误={(error.Length > 0 ? error : "-")}");
                            var item = items.FirstOrDefault(i => i.Code == card.Uid);
                            if (item == null) report.AppendLine("② 没找到刚上传的那条（按卡片码 " + card.Uid + " 匹配）");
                            else
                            {
                                report.AppendLine($"③ 拉回：RichXaml={(item.RichXaml.Length > 0 ? item.RichXaml.Length + " 字符" : "空（会退化成纯文本块）")}，块 {(item.Blocks?.Count ?? 0)} 个（图 {(item.Blocks?.Count(b => b.Type == "img") ?? 0)} 张），正文 {item.Body.Length} 字");
                                var applied = Services.FeishuBitable.Apply(store2, new[] { item });
                                var got = store2.Cards.FirstOrDefault(c => c.Uid == card.Uid) ?? store2.Cards.FirstOrDefault();
                                report.AppendLine($"④ 落地：新增 {applied.Created} 更新 {applied.Updated}；TypeIsRich={got?.TypeIsRich} HasFormatting={got?.HasFormatting} 图片块={got?.Blocks.Count(b => b.Type == "img")}");
                                if (got != null)
                                {
                                    report.AppendLine("   正文：" + (got.PlainText.Length > 90 ? got.PlainText.Substring(0, 90) : got.PlainText).Replace("\r", "").Replace("\n", " / "));
                                    var backDoc = Services.RichTextConverter.Deserialize(got.RichXaml);
                                    report.AppendLine("   重建文档段落 " + (backDoc?.Blocks.Count ?? -1) + " 个");
                                    try
                                    {
                                        var viewer = new System.Windows.Controls.FlowDocumentScrollViewer { Document = backDoc, Padding = new Thickness(0) };
                                        var win = new System.Windows.Window
                                        {
                                            Width = 760,
                                            Height = 620,
                                            WindowStyle = System.Windows.WindowStyle.None,
                                            ShowInTaskbar = false,
                                            Background = System.Windows.Media.Brushes.White,
                                            Content = new System.Windows.Controls.Border { Padding = new Thickness(22), Child = viewer },
                                            Left = -2200,
                                            Top = 0
                                        };
                                        win.Show();
                                        win.UpdateLayout();
                                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Max(1, win.ActualWidth), (int)Math.Max(1, win.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                                        rtb.Render(win);
                                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                                        using (var fs = File.Create(Path.Combine(Directory.GetCurrentDirectory(), "shot_rich_pulled.png"))) enc.Save(fs);
                                        win.Close();
                                        report.AppendLine("   截图：shot_rich_pulled.png（拉回来那张卡的样子）");
                                    }
                                    catch (Exception ex) { report.AppendLine("   截图失败：" + ex.Message); }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "rich-sync.txt"), report.ToString());
                    Log("rich-sync-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--demo-conn-test-list"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                Views.ConnectionTestDialog.Demo = true;
                Views.ConnectionTestDialog.DemoFile = "shot_conn_list.png";
                Views.ConnectionTestDialog.Show(null, FakeDiag(false), Services.AppSettings.Load());
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "conn-demo-list.txt"), "DEMO-DONE");
                Current.Shutdown();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：测试连接弹窗长什么样（假报告，不联网）
        if (e.Args.Contains("--demo-conn-test") || e.Args.Contains("--demo-conn-test-ok"))
        {
            var okDemo = e.Args.Contains("--demo-conn-test-ok");
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                Views.ConnectionTestDialog.Demo = true;
                Views.ConnectionTestDialog.DemoFile = okDemo ? "shot_conn_ok.png" : "shot_conn_test.png";
                Views.ConnectionTestDialog.Show(null, FakeDiag(okDemo), Services.AppSettings.Load());
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), okDemo ? "conn-demo-ok.txt" : "conn-demo.txt"), "DEMO-DONE");
                Current.Shutdown();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：把密钥 / 表格地址故意改坏，验证诊断能不能报对类别（只在内存里改，不写设置）
        if (e.Args.Contains("--conn-diag-badkey") || e.Args.Contains("--conn-diag-badtable") || e.Args.Contains("--conn-diag-badpending"))
        {
            var badKey = e.Args.Contains("--conn-diag-badkey");
            var badPending = e.Args.Contains("--conn-diag-badpending");
            var outName = badKey ? "conn-diag-badkey.txt" : badPending ? "conn-diag-badpending.txt" : "conn-diag-badtable.txt";
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var settings = Services.AppSettings.Load();
                if (badKey)
                    settings.FeishuAppSecret = Services.SecretBox.Protect("not-a-real-secret-000000000000");
                else if (badPending)
                    settings.FeishuBitablePendingTableId = "tblNotARealPending";
                else
                    settings.FeishuBitableTableId = "tblNotARealTableId";
                Services.FeishuBitable.ResetAppProbe();
                var rep = await Services.FeishuBitable.DiagnoseAsync(settings);
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), outName),
                    "Kind = " + rep.Kind + "\nOk = " + rep.Ok + "\n" + rep.PlainText());
                Current.Shutdown();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：真跑一次「测试连接」分项诊断，把纯文本结果写文件（只读，不改表）
        if (e.Args.Contains("--conn-diag-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var rep = await Services.FeishuBitable.DiagnoseAsync(Services.AppSettings.Load());
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "conn-diag.txt"), rep.PlainText());
                Current.Shutdown();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：签名弹窗长什么样（截图后按默认签名确认，不落库）
        if (e.Args.Contains("--demo-signature"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                Views.CardSignature.Demo = true;
                var name = Views.CardSignature.Ask(null, new Card { Title = "演示卡" });
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "signature-demo.txt"),
                    $"返回签名 = {name}\nDEMO-DONE");
                Current.Shutdown();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：单表模式（只用正式表）——新卡写一行，改动覆盖同一行，状态恒为「正常」（v1.2.55）
        if (e.Args.Contains("--bitable-single-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                var settings = Services.AppSettings.Load();
                try
                {
                    string FieldText(System.Text.Json.JsonElement fields, string name)
                    {
                        if (!fields.TryGetProperty(name, out var v)) return "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.String) return v.GetString() ?? "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Array)
                            return string.Concat(v.EnumerateArray().Select(x =>
                                x.ValueKind == System.Text.Json.JsonValueKind.Object && x.TryGetProperty("text", out var t)
                                    ? t.GetString() : ""));
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Object && v.TryGetProperty("text", out var o))
                            return o.GetString() ?? "";
                        return v.ToString();
                    }

                    var app = settings.FeishuBitableAppToken.Trim();
                    var formal = settings.FeishuBitableTableId.Trim();
                    report.AppendLine($"app={app} 正式表={formal} 模式={settings.FeishuTableMode}");
                    if (!settings.FeishuConnected) throw new InvalidOperationException("还没有填飞书应用凭证");
                    if (formal.Length == 0) throw new InvalidOperationException("还没有填正式表 table_id");

                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-single-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var code = Services.CardCode.New();
                    var card = new Card
                    {
                        Title = "单表自测",
                        Cat1 = "自测",
                        KeywordsRaw = "single table test",
                        PlainText = "第一版正文",
                        Uid = code,
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock> { new() { Type = "text", Content = "第一版正文" } }
                    };
                    store.Save(card);

                    var (ok1, msg1) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    var firstRec = card.SourceId;
                    report.AppendLine("① 新卡写入正式表：" + (ok1 ? "OK " : "失败 ") + msg1 + $"（记录号={firstRec}）");

                    var (token, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    if (token.Length == 0) throw new InvalidOperationException("拿不到 token：" + terr);
                    var (rows1, e1) = await Services.FeishuBitable.ListAsync(settings, token, formal);
                    var mine1 = rows1.Where(r => FieldText(r.Fields, "卡片码") == code).ToList();
                    report.AppendLine($"   回读：同码行数={mine1.Count} 状态={string.Join("/", mine1.Select(r => FieldText(r.Fields, "状态")))} {e1}");

                    card.Title = "单表自测（改过）";
                    card.PlainText = "第二版正文（改过）";
                    card.Blocks = new List<ContentBlock> { new() { Type = "text", Content = "第二版正文（改过）" } };
                    card.UpdatedAt = DateTime.Now.AddMinutes(1);
                    store.Save(card);
                    var (ok2, msg2) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("② 改动覆盖同一行：" + (ok2 ? "OK " : "失败 ") + msg2 + $"（记录号={card.SourceId}）");

                    var (rows2, _) = await Services.FeishuBitable.ListAsync(settings, token, formal);
                    var mine2 = rows2.Where(r => FieldText(r.Fields, "卡片码") == code).ToList();
                    var state2 = mine2.Count > 0 ? FieldText(mine2[0].Fields, "状态") : "";
                    var title2 = mine2.Count > 0 ? FieldText(mine2[0].Fields, "标题") : "";
                    var body2 = mine2.Count > 0 ? FieldText(mine2[0].Fields, "正文") : "";
                    var sameRec = string.Equals(firstRec, card.SourceId, StringComparison.Ordinal);
                    report.AppendLine($"   回读：同码行数={mine2.Count} 状态={state2} 标题={title2} 正文含第二版={body2.Contains("第二版")} 记录号未变={sameRec}");

                    var pass = ok1 && mine1.Count == 1 && mine2.Count == 1 && state2.StartsWith("正常")
                               && body2.Contains("第二版") && sameRec && firstRec.StartsWith("rec");
                    report.AppendLine(pass ? "SINGLE-TEST-PASS" : "SINGLE-TEST-FAIL");

                    // 收尾：自测写进正式表的那行置「已删除」，别留在正式数据里
                    if (mine2.Count > 0)
                    {
                        var (cok, cerr) = await Services.FeishuBitable.SetRecordStateAsync(app, formal, token, mine2[0].Id, "已删除");
                        report.AppendLine("清理（置已删除）：" + (cok ? "OK" : cerr));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    try { settings.Save(); } catch { /* 忽略 */ }
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-single-test.txt"), report.ToString());
                    Log("bitable-single-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：同步耗时对比（v1.2.56）——冷启动全量 vs 本地已一致 vs 再点一次
        // 用法：ChatSnippet.exe --pull-bench
        if (e.Args.Contains("--pull-bench"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    report.AppendLine("表结构=仅正式表");
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-pull-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);

                    var sw1 = System.Diagnostics.Stopwatch.StartNew();
                    var (items1, scanned1, error1) = await Services.FeishuBitable.FetchAsync(settings, store);
                    sw1.Stop();
                    report.AppendLine($"① 本地空库（相当于首次全量）：扫 {scanned1} 行，待落地 {items1.Count} 条，耗时 {sw1.ElapsedMilliseconds} ms" +
                                      (error1.Length > 0 ? "，错误=" + error1 : ""));
                    var (c1, u1, r1) = Services.FeishuBitable.Apply(store, items1);
                    report.AppendLine($"   落地：新增 {c1} / 更新 {u1} / 删除 {r1}，本地共 {store.Cards.Count} 张");
                    if (Services.FeishuBitable.LastCacheCleanup.Length > 0)
                        report.AppendLine("   清理：" + Services.FeishuBitable.LastCacheCleanup);

                    var sw2 = System.Diagnostics.Stopwatch.StartNew();
                    var (items2, scanned2, error2) = await Services.FeishuBitable.FetchAsync(settings, store);
                    sw2.Stop();
                    report.AppendLine($"② 本地已一致后再点一次：扫 {scanned2} 行，待落地 {items2.Count} 条，耗时 {sw2.ElapsedMilliseconds} ms" +
                                      (error2.Length > 0 ? "，错误=" + error2 : ""));

                    var sw3 = System.Diagnostics.Stopwatch.StartNew();
                    var (items3, _, error3) = await Services.FeishuBitable.FetchAsync(settings, store);
                    sw3.Stop();
                    report.AppendLine($"③ 第三次（图片全命中缓存）：待落地 {items3.Count} 条，耗时 {sw3.ElapsedMilliseconds} ms" +
                                      (error3.Length > 0 ? "，错误=" + error3 : ""));
                    if (Services.FeishuBitable.LastCacheCleanup.Length > 0)
                        report.AppendLine("   清理：" + Services.FeishuBitable.LastCacheCleanup);
                    report.AppendLine("PULL-BENCH-DONE");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "pull-bench.txt"), report.ToString());
                    Log("pull-bench 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：上传大 BMP 应被转成同尺寸无损 PNG（v1.2.73 起，替代旧的 JPEG 压缩口径）
        // 用法：ChatSnippet.exe --upload-bmp-test
        if (e.Args.Contains("--upload-bmp-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-bmp-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var bmpPath = Path.Combine(dir, "big.bmp");
                    using (var bmp = new System.Drawing.Bitmap(2400, 1800))
                    {
                        using var g = System.Drawing.Graphics.FromImage(bmp);
                        g.Clear(System.Drawing.Color.White);
                        using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.SteelBlue);
                        g.FillEllipse(brush, 200, 200, 1200, 900);
                        using var font = new System.Drawing.Font("Microsoft YaHei", 60);
                        g.DrawString("BMP 压缩自测", font, System.Drawing.Brushes.DarkSlateGray, 300, 1400);
                        bmp.Save(bmpPath, System.Drawing.Imaging.ImageFormat.Bmp);
                    }
                    var originalSize = new FileInfo(bmpPath).Length;

                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var code = Services.CardCode.New();
                    var card = new Card
                    {
                        Title = "BMP 压缩自测",
                        Cat1 = "自测",
                        KeywordsRaw = "bmp compress test",
                        PlainText = "带一张 2400×1800 的 BMP",
                        Uid = code,
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock>
                        {
                            new() { Type = "text", Content = "带一张 2400×1800 的 BMP" },
                            new() { Type = "img", Src = bmpPath, Name = "big.bmp" }
                        }
                    };
                    store.Save(card);
                    report.AppendLine($"原图：{originalSize / 1048576.0:0.00} MB（{bmpPath}）");

                    var (ok, msg) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("上传：" + (ok ? "OK " : "失败 ") + msg);

                    var (token, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    if (token.Length == 0) throw new InvalidOperationException("拿不到 token：" + terr);
                    var table = settings.FeishuSingleTable ? settings.FeishuBitableTableId.Trim() : settings.FeishuBitablePendingTableId.Trim();
                    var recordId = card.SourceId.Length > 0 ? card.SourceId : card.PendingRecordId;
                    System.Text.Json.JsonElement recFields = default;
                    string readError = "";
                    for (var attempt = 0; attempt < 5; attempt++)
                    {
                        if (attempt > 0) await Task.Delay(800);
                        var (f2, e2) = await Services.FeishuBitable.GetRecordAsync(settings, token, table, recordId);
                        recFields = f2;
                        readError = e2;
                        if (readError.Length == 0) break;
                    }
                    var uploaded = 0L;
                    var fileName = "";
                    var fileType = "";
                    if (recFields.ValueKind == System.Text.Json.JsonValueKind.Object && recFields.TryGetProperty("图片", out var imgs)
                        && imgs.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var a in imgs.EnumerateArray())
                        {
                            if (a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var v)) uploaded += v;
                            if (a.TryGetProperty("name", out var nm) && nm.ValueKind == System.Text.Json.JsonValueKind.String) fileName = nm.GetString() ?? "";
                            if (a.TryGetProperty("type", out var tp) && tp.ValueKind == System.Text.Json.JsonValueKind.String) fileType = tp.GetString() ?? "";
                        }
                    }
                    report.AppendLine($"记录 {recordId}（{table}）读取错误={(readError.Length > 0 ? readError : "-")}");
                    report.AppendLine($"飞书侧附件：{fileName} / {fileType} / {uploaded / 1024.0:0} KB");
                    report.AppendLine(uploaded > 0 && uploaded < originalSize / 2 && fileType.Contains("png")
                        ? "BMP-TEST-PASS（已转成无损 PNG）" : "BMP-TEST-FAIL");

                    if (recordId.Length > 0)
                    {
                        var (cok, cerr) = await Services.FeishuBitable.SetRecordStateAsync(settings.FeishuBitableAppToken, table, token, recordId, "已删除");
                        report.AppendLine("清理（置已删除）：" + (cok ? "OK" : cerr));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "upload-bmp-test.txt"), report.ToString());
                    Log("upload-bmp-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：已进正式表的卡改了再交一次 —— 应落成「待更新」并复用同一行，正式表不写（v1.2.37）
        if (e.Args.Contains("--bitable-update-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    string FieldText(System.Text.Json.JsonElement fields, string name)
                    {
                        if (!fields.TryGetProperty(name, out var v)) return "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.String) return v.GetString() ?? "";
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Array)
                            return string.Concat(v.EnumerateArray().Select(x =>
                                x.ValueKind == System.Text.Json.JsonValueKind.Object && x.TryGetProperty("text", out var t)
                                    ? t.GetString() : ""));
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Object && v.TryGetProperty("text", out var o))
                            return o.GetString() ?? "";
                        return v.ToString();
                    }

                    var settings = Services.AppSettings.Load();
                    var app = settings.FeishuBitableAppToken.Trim();
                    var pendingTable = settings.FeishuBitablePendingTableId.Trim();
                    report.AppendLine($"app={app} 待校验表={pendingTable}");
                    if (pendingTable.Length == 0) throw new InvalidOperationException("还没有填待校验表 table_id");

                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-upd-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);
                    var code = Services.CardCode.New();
                    // SourceId 用 rec 开头 = 模拟「这张卡的内容已经在正式表里」
                    var card = new Card
                    {
                        Title = "待更新自测",
                        Cat1 = "自测",
                        KeywordsRaw = "update state test",
                        PlainText = "第一版正文",
                        SourceId = "recSELFTEST0001",
                        Uid = code,
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock> { new() { Type = "text", Content = "第一版正文" } }
                    };
                    store.Save(card);

                    var (ok1, msg1) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("第一次上传: " + (ok1 ? "OK " : "失败 ") + msg1);

                    var (token, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    if (token.Length == 0) throw new InvalidOperationException("拿不到 token：" + terr);
                    var (rows1, e1) = await Services.FeishuBitable.ListAsync(settings, token, pendingTable);
                    var mine1 = rows1.Where(r => FieldText(r.Fields, "卡片码") == code).ToList();
                    report.AppendLine($"第一次读回：同卡片码行数={mine1.Count}  状态={string.Join("/", mine1.Select(r => FieldText(r.Fields, "状态")))}  {e1}");

                    card.PlainText = "第二版正文（改过）";
                    card.Blocks = new List<ContentBlock> { new() { Type = "text", Content = "第二版正文（改过）" } };
                    card.UpdatedAt = DateTime.Now.AddMinutes(1);
                    store.Save(card);
                    var (ok2, msg2) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("第二次上传: " + (ok2 ? "OK " : "失败 ") + msg2);

                    var (rows2, _) = await Services.FeishuBitable.ListAsync(settings, token, pendingTable);
                    var mine2 = rows2.Where(r => FieldText(r.Fields, "卡片码") == code).ToList();
                    var state2 = mine2.Count > 0 ? FieldText(mine2[0].Fields, "状态") : "";
                    var body2 = mine2.Count > 0 ? FieldText(mine2[0].Fields, "正文") : "";
                    report.AppendLine($"第二次读回：同卡片码行数={mine2.Count}  状态={state2}  正文含「第二版」={body2.Contains("第二版")}");
                    report.AppendLine(mine2.Count == 1 && state2.Contains("待更新") && body2.Contains("第二版")
                        ? "UPD-TEST-PASS" : "UPD-TEST-FAIL");

                    if (mine2.Count > 0)
                    {
                        var (cok, cerr) = await Services.FeishuBitable.UpdateRecordAsync(app, pendingTable, token, mine2[0].Id, card, "已退回");
                        report.AppendLine("清理(置已退回): " + (cok ? "OK" : cerr));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-update-test.txt"), report.ToString());
                    Log("bitable-update-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：Excel 导入的卡（富文本 + 嵌图）能不能原样交进待校验表（v1.2.37 补的端到端）
        var e2eImportAt = Array.IndexOf(e.Args, "--e2e-import-upload");
        if (e2eImportAt >= 0 && e2eImportAt + 1 < e.Args.Length)
        {
            _ = RunE2eImportUploadAsync(e.Args[e2eImportAt + 1]);
            return;
        }

        // 自测：图片同步（没有上传素材权限时应走「内嵌进正文」，并能回读还原成文件）
        if (e.Args.Contains("--bitable-image-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-img-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    var store = new CardStore(Path.Combine(dir, "cards.db"), seedIfEmpty: false);

                    var imgPath = Path.Combine(dir, "小图.png");
                    using (var bmp = new System.Drawing.Bitmap(320, 240))
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.Clear(System.Drawing.Color.FromArgb(110, 88, 226));
                        g.DrawString("ChatSnippet", new System.Drawing.Font("Segoe UI", 20), System.Drawing.Brushes.White, 20, 90);
                        bmp.Save(imgPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    report.AppendLine("测试图: " + imgPath + " " + new FileInfo(imgPath).Length + " 字节");

                    var card = new Card
                    {
                        Title = "图片内嵌自测",
                        Cat1 = "自测",
                        KeywordsRaw = "image inline",
                        PlainText = "带一张小图，验证没有上传权限时也能把图带过去。",
                        UpdatedAt = DateTime.Now,
                        Blocks = new List<ContentBlock>
                        {
                            new() { Type = "text", Content = "带一张小图，验证没有上传权限时也能把图带过去。" },
                            new() { Type = "img", Src = imgPath }
                        }
                    };
                    store.Save(card);

                    var (ok, msg) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                    report.AppendLine("上传: " + (ok ? "OK " : "失败 ") + msg);
                    report.AppendLine($"附件={Services.FeishuBitable.LastImageUploaded} 内嵌={Services.FeishuBitable.LastImageInline} 警告={Services.FeishuBitable.LastImageWarning}");

                    var (token, _) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    var pendingTable = settings.FeishuBitablePendingTableId.Trim();
                    var (rows, _) = await Services.FeishuBitable.ListAsync(settings, token, pendingTable);
                    var hit = rows.Where(r => r.Id == card.PendingRecordId).ToList();
                    if (hit.Count > 0)
                    {
                        var f = hit[0].Fields;
                        var json = f.TryGetProperty("正文", out var j)
                            ? (j.ValueKind == System.Text.Json.JsonValueKind.Array
                                ? string.Concat(j.EnumerateArray().Select(x => x.TryGetProperty("text", out var tx) ? tx.GetString() : ""))
                                : j.ToString())
                            : "";
                        report.AppendLine("正文长度=" + json.Length + " 含 data:=" + json.Contains("data:image"));
                        var parsed = Services.FeishuCardJson.Parse(json);
                        report.AppendLine("回读块=" + parsed.Blocks.Count + " [" + string.Join(",", parsed.Blocks.Select(b => b.Type)) + "]");
                        var back = Path.Combine(dir, "回读");
                        Directory.CreateDirectory(back);
                        // 有上传素材权限时图片走「图片」附件字段，正文 JSON 里只留占位（Src 为空 + file_token），
                        // 所以还原要照 FeishuBitable.FetchAsync 的同一条路：拿附件 tmp_url 换预签名直链再下载
                        var attach = new List<(string Url, string Name, string Token)>();
                        if (f.TryGetProperty("图片", out var ims) && ims.ValueKind == System.Text.Json.JsonValueKind.Array)
                            foreach (var one in ims.EnumerateArray())
                                attach.Add((
                                    one.TryGetProperty("tmp_url", out var u) ? u.GetString() ?? "" : "",
                                    one.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
                                    one.TryGetProperty("file_token", out var tk) ? tk.GetString() ?? "" : ""));
                        report.AppendLine("附件字段条数=" + attach.Count);
                        var idx = 0;
                        foreach (var a in attach)
                        {
                            idx++;
                            var (direct, rerr) = await Services.FeishuMedia.ResolveDownloadUrlAsync(a.Url, token);
                            if (direct.Length == 0)
                            {
                                report.AppendLine($"  还原图片{idx}: 失败（换直链）{rerr}");
                                continue;
                            }
                            var (path, derr) = await Services.FeishuMedia.DownloadAsync(direct, back,
                                string.IsNullOrEmpty(a.Name) ? $"回读{idx}.png" : a.Name);
                            var same = path.Length > 0 && new FileInfo(path).Length == new FileInfo(imgPath).Length;
                            report.AppendLine($"  还原图片{idx}: " + (path.Length > 0
                                ? $"{path} {new FileInfo(path).Length} 字节（原图 {new FileInfo(imgPath).Length} 字节）{(same ? " 一致 PASS" : " 不一致 FAIL")}"
                                : "失败 " + derr));
                        }
                        if (attach.Count == 0)
                            report.AppendLine("  还原图片: 附件字段为空（这次走的是内嵌 data URL 分支）");
                        var imgsText = f.TryGetProperty("图片", out var im) ? im.ToString() : "";
                        report.AppendLine("图片附件字段: " + (imgsText.Length == 0 ? "空（符合无权限时的预期）" : imgsText.Substring(0, Math.Min(200, imgsText.Length))));

                        card.Uid = "SK-TESTIMG-DEL";
                        var (cok, cerr) = await Services.FeishuBitable.UpdateRecordAsync(settings.FeishuBitableAppToken.Trim(), pendingTable, token, card.PendingRecordId, card, "已退回");
                        report.AppendLine("清理(置已退回): " + (cok ? "OK" : cerr));
                    }
                    else report.AppendLine("没找到刚提交的记录：" + card.PendingRecordId);
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "bitable-image-test.txt"), report.ToString());
                    Log("bitable-image-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：正文 JSON 的图文顺序（离线，不联网）：blocks 卡与富文本卡都要图在原文位置
        if (e.Args.Contains("--order-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-order-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);

                    static string MakePng(string path, System.Windows.Media.Color color)
                    {
                        var dv = new System.Windows.Media.DrawingVisual();
                        using (var dc = dv.RenderOpen())
                            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(color), null,
                                new System.Windows.Rect(0, 0, 60, 40));
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(60, 40, 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(dv);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using var fs = File.Create(path);
                        enc.Save(fs);
                        return path;
                    }

                    var p1 = MakePng(Path.Combine(dir, "one.png"), System.Windows.Media.Colors.OrangeRed);
                    var p2 = MakePng(Path.Combine(dir, "two.png"), System.Windows.Media.Colors.SteelBlue);

                    static string Seq(IEnumerable<ContentBlock> blocks) => string.Join(" / ", blocks.Select(b =>
                        b.Type switch
                        {
                            "img" => "img" + (string.IsNullOrEmpty(b.Src) ? "(占位)" : ""),
                            "hyperlink" => "link",
                            _ => "text"
                        }));

                    // 1) 普通块卡：文字-图-文字-图
                    var blocksCard = new Card
                    {
                        Title = "块卡顺序自测",
                        PlainText = "第一段\n第二段",
                        Blocks = new List<ContentBlock>
                        {
                            new() { Type = "text", Content = "第一段" },
                            new() { Type = "img", Src = p1 },
                            new() { Type = "text", Content = "第二段" },
                            new() { Type = "img", Src = p2 }
                        }
                    };
                    var doc1 = Services.FeishuCardJson.Build(blocksCard, dir);
                    var json1 = Services.FeishuCardJson.Serialize(doc1);
                    var parsed1 = Services.FeishuCardJson.Parse(json1);
                    var seq1 = Seq(parsed1.Blocks);
                    report.AppendLine("[块卡] 期望 text / img(占位) / text / img(占位)");
                    report.AppendLine("[块卡] 回读 " + seq1 + (seq1 == "text / img(占位) / text / img(占位)" ? "  → PASS" : "  → FAIL"));

                    // 2) 富文本卡：段落-段内图-段落-段内图
                    var fdoc = new System.Windows.Documents.FlowDocument();
                    fdoc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("甲段文字")));
                    var q1 = new System.Windows.Documents.Paragraph();
                    q1.Inlines.Add(new System.Windows.Documents.Run("乙段带的图 "));
                    q1.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new System.Windows.Controls.Image
                    {
                        Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(p1)), Width = 60, Height = 40
                    }));
                    fdoc.Blocks.Add(q1);
                    fdoc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("丙段文字")));
                    var q2 = new System.Windows.Documents.Paragraph();
                    q2.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new System.Windows.Controls.Image
                    {
                        Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(p2)), Width = 60, Height = 40
                    }));
                    fdoc.Blocks.Add(q2);
                    var range = new System.Windows.Documents.TextRange(fdoc.ContentStart, fdoc.ContentEnd);
                    using var pkgStream = new MemoryStream();
                    range.Save(pkgStream, System.Windows.DataFormats.XamlPackage);

                    var richAssets = Path.Combine(dir, "rich-assets");
                    var richCard = new Card
                    {
                        Title = "富文本顺序自测",
                        RichXaml = Convert.ToBase64String(pkgStream.ToArray()),
                        PlainText = "甲段文字\n乙段带的图\n丙段文字"
                    };
                    var doc2 = Services.FeishuCardJson.Build(richCard, richAssets);
                    report.AppendLine("[富文本] blocks: " + string.Join(" / ",
                        doc2.blocks.Select(b => b.t + "(p=" + b.p + "," + b.name + ")")));
                    report.AppendLine("[富文本] 段落 ims: " + string.Join(",", doc2.rich?.Select(x => x.ims) ?? new List<int>()));
                    // 模拟上传：给每个图块打上 file_token
                    var t = 0;
                    foreach (var b in doc2.blocks.Where(b => b.t == "img")) b.token = "TOK" + (++t);
                    var json2 = Services.FeishuCardJson.Serialize(doc2);
                    var parsed2 = Services.FeishuCardJson.Parse(json2);
                    var seq2 = Seq(parsed2.Blocks);
                    report.AppendLine("[富文本] 期望 text / text / img(占位) / text / img(占位)");
                    report.AppendLine("[富文本] 回读 " + seq2
                        + (seq2 == "text / text / img(占位) / text / img(占位)" ? "  → PASS" : "  → FAIL"));
                    report.AppendLine("[富文本] 占位图 token: " + string.Join(",",
                        parsed2.Blocks.Where(b => b.Type == "img").Select(b => b.Token ?? "-")));
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "order-test.txt"), report.ToString());
                    Log("order-test 完成");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 维护用：把本地某张卡按当前内容重新上传到待校验表（按卡片码或标题找），用于修复上传错的图
        var uploadCardIdx = Array.IndexOf(e.Args, "--upload-card");
        if (uploadCardIdx >= 0 && uploadCardIdx + 1 < e.Args.Length)
        {
            var key = e.Args[uploadCardIdx + 1];
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var store = new CardStore();
                    var card = store.Cards.FirstOrDefault(c => c.Uid == key)
                               ?? store.Cards.FirstOrDefault(c => c.Title == key);
                    if (card == null) report.AppendLine("没找到卡片：" + key);
                    else
                    {
                        report.AppendLine($"卡片「{card.Title}」uid={card.Uid} 待校验={card.PendingRecordId} 富文本={card.TypeIsRich} 块图={card.Blocks.Count(b => b.Type == "img")}");
                        var (ok, msg) = await Services.FeishuBitable.UploadCardAsync(settings, store, card);
                        report.AppendLine("上传: " + (ok ? "OK " : "失败 ") + msg);
                        report.AppendLine("附件=" + Services.FeishuBitable.LastImageUploaded + " 内嵌=" + Services.FeishuBitable.LastImageInline + " 警告=" + Services.FeishuBitable.LastImageWarning);

                        var (token, _) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                        var pending = settings.FeishuBitablePendingTableId.Trim();
                        var (rows, _) = await Services.FeishuBitable.ListAsync(settings, token, pending);
                        var hit = card.PendingRecordId.Length > 0
                            ? rows.FirstOrDefault(r => r.Id == card.PendingRecordId)
                            : default;
                        if (hit.Id != null && hit.Id.Length > 0 && hit.Fields.TryGetProperty("图片", out var imgs) && imgs.ValueKind == System.Text.Json.JsonValueKind.Array)
                            foreach (var im in imgs.EnumerateArray())
                                report.AppendLine($"   附件 token={im.GetProperty("file_token").GetString()} name={im.GetProperty("name").GetString()} size={im.GetProperty("size").GetInt64()}");
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "upload-card.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：渲染某张卡在面板里的预览图（--preview-shot <卡片码或标题>）
        var previewIdx = Array.IndexOf(e.Args, "--preview-shot");
        if (previewIdx >= 0 && previewIdx + 1 < e.Args.Length)
        {
            var key = e.Args[previewIdx + 1];
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var store = new CardStore();
                    var card = store.Cards.FirstOrDefault(c => c.Uid == key)
                               ?? store.Cards.FirstOrDefault(c => c.Title == key);
                    if (card == null) report.AppendLine("没找到卡片：" + key);
                    else
                    {
                        report.AppendLine($"卡片「{card.Title}」富文本={(string.IsNullOrWhiteSpace(card.RichXaml) ? "否" : "是")} 块数={card.Blocks.Count}");
                        var shot = Views.CardDocConverter.Render(card);
                        if (shot is System.Windows.Media.Imaging.RenderTargetBitmap bmp)
                        {
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                            using var fs = File.Create(Path.Combine(Directory.GetCurrentDirectory(), "preview-shot.png"));
                            enc.Save(fs);
                            report.AppendLine($"已出图 preview-shot.png {bmp.PixelWidth}x{bmp.PixelHeight}");
                        }
                        else report.AppendLine("预览渲染返回空（这张卡没有图）");
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "preview-shot.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：富文本段落/图片位置编码（独立块图 vs 段落内图），离线跑
        if (e.Args.Contains("--rich-para-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var assets = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "feishu-assets");
                    // 测试图自己造，不依赖当前目录里有没有截图（以前缺文件会直接抛 EndInit 异常）
                    var bmp = MakeTestImage(160, 100, "ChatSnippet");

                    System.Windows.Controls.Image Pic() => new()
                    {
                        Source = bmp,
                        Stretch = System.Windows.Media.Stretch.Uniform,
                        Width = Math.Min(240, bmp.Width)
                    };

                    // 甲：图片独立成块（BlockUIContainer）——编辑器里插入的图就是这种
                    var docA = new System.Windows.Documents.FlowDocument();
                    docA.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第一段")));
                    docA.Blocks.Add(new System.Windows.Documents.BlockUIContainer(Pic()));
                    docA.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第三段")));
                    ReportRich(docA, "甲·独立块图", assets, report);

                    // 乙：图片在段落内（InlineUIContainer）
                    var docB = new System.Windows.Documents.FlowDocument();
                    docB.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第一段")));
                    var p2 = new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("段内图："));
                    p2.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Pic()));
                    docB.Blocks.Add(p2);
                    docB.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("第三段")));
                    ReportRich(docB, "乙·段内图", assets, report);
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "rich-para-test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：只算出这张卡要上传的正文 JSON（不联网），用来看图片段落号/格式编码对不对
        var jsonOfIdx = Array.IndexOf(e.Args, "--json-of");
        if (jsonOfIdx >= 0 && jsonOfIdx + 1 < e.Args.Length)
        {
            var key = e.Args[jsonOfIdx + 1];
            try
            {
                var store = new CardStore();
                var card = store.Cards.FirstOrDefault(c => c.Uid == key)
                           ?? store.Cards.FirstOrDefault(c => c.Title == key);
                var report = card == null
                    ? "没找到卡片：" + key
                    : "卡片：" + card.Title + " 富文本=" + card.TypeIsRich + "\n"
                      + Services.FeishuCardJson.Serialize(
                          Services.FeishuCardJson.Build(card, Path.Combine(
                              Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                              "ChatSnippet", "feishu-assets")));
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "json-of.txt"), report);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "json-of.txt"), "异常: " + ex);
            }
            Current.Shutdown();
            return;
        }

        // 自测：程序化打开富文本编辑器并截图（--editor-shot <卡片码或标题>）
        var editorShotIdx = Array.IndexOf(e.Args, "--editor-shot");
        if (editorShotIdx >= 0 && editorShotIdx + 1 < e.Args.Length)
        {
            var key = e.Args[editorShotIdx + 1];
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var store = new CardStore();
                    var card = store.Cards.FirstOrDefault(c => c.Uid == key)
                               ?? store.Cards.FirstOrDefault(c => c.Title == key);
                    if (card == null) report.AppendLine("没找到卡片：" + key);
                    else
                    {
                        var editor = new Views.RichCardEditor(store, card)
                        {
                            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                            Left = 40,
                            Top = 40,
                        };
                        editor.Show();
                        editor.UpdateLayout();
                        editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                        var root = editor.Content as System.Windows.FrameworkElement;
                        if (root != null && root.ActualWidth > 10 && root.ActualHeight > 10)
                        {
                            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                (int)root.ActualWidth, (int)root.ActualHeight, 96, 96,
                                System.Windows.Media.PixelFormats.Pbgra32);
                            bmp.Render(root);
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                            using (var fs = File.Create(Path.Combine(Directory.GetCurrentDirectory(), "editor-shot.png")))
                                enc.Save(fs);
                            report.AppendLine($"已截图 editor-shot.png  {root.ActualWidth:F0}x{root.ActualHeight:F0}");
                        }

                        int bold = 0, italic = 0, under = 0, lists = 0, images = 0;
                        var doc = editor.EditorBox.Document;
                        void WalkInlines(System.Windows.Documents.InlineCollection inlines)
                        {
                            foreach (var inl in inlines)
                            {
                                switch (inl)
                                {
                                    case System.Windows.Documents.Bold b: bold++; WalkInlines(b.Inlines); break;
                                    case System.Windows.Documents.Italic it: italic++; WalkInlines(it.Inlines); break;
                                    case System.Windows.Documents.Underline u: under++; WalkInlines(u.Inlines); break;
                                    case System.Windows.Documents.Hyperlink: break;
                                    case System.Windows.Documents.Span s: WalkInlines(s.Inlines); break;
                                    case System.Windows.Documents.InlineUIContainer: images++; break;
                                }
                            }
                        }
                        void WalkBlocks(System.Windows.Documents.BlockCollection blocks)
                        {
                            foreach (var blk in blocks)
                            {
                                switch (blk)
                                {
                                    case System.Windows.Documents.List list:
                                        lists++;
                                        foreach (var item in list.ListItems) WalkBlocks(item.Blocks);
                                        break;
                                    case System.Windows.Documents.Paragraph p:
                                        WalkInlines(p.Inlines);
                                        break;
                                }
                            }
                        }
                        WalkBlocks(doc.Blocks);
                        report.AppendLine($"编辑器文档：列表{lists} 粗{bold} 斜{italic} 下划{under} 图{images} 段落{doc.Blocks.Count}");
                        var plain = new System.Windows.Documents.TextRange(doc.ContentStart, doc.ContentEnd).Text;
                        report.AppendLine("残留星号=" + (plain.Contains("**") ? "有" : "无"));
                        report.AppendLine("正文前 80 字：" + (plain.Length > 80 ? plain.Substring(0, 80) : plain).Replace("\r", "").Replace("\n", "|"));
                        editor.Close();
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "editor-shot.txt"), report.ToString());
                    Task.Delay(300).ContinueWith(_ => Dispatcher.Invoke(() => Current.Shutdown()));
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：块卡正文的 Markdown 字体记号能不能还原成真实格式（渲染成 PNG 人工核验）
        if (e.Args.Contains("--markdown-doc-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var shot = Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_preview.png");
                    var blocks = new List<ContentBlock>
                    {
                        new() { Type = "text", Content = "**2121212：**\n" },
                        new() { Type = "img", Src = shot },
                        new() { Type = "text", Content = "• **12】**" },
                        new() { Type = "text", Content = "• **21212**" },
                        new() { Type = "text", Content = "1. 第一项 *斜体*" },
                        new() { Type = "text", Content = "2. 第二项 __下划线__ 与 ~~删除线~~ 以及 `inline code`" },
                        new() { Type = "text", Content = "链接测试 [示例公司](https://example.com)" },
                        new() { Type = "text", Content = "2323： 普通段落没有记号" },
                    };
                    RenderDocReport(Views.MarkdownDoc.Build(blocks, 240), "markdown-doc-test.png", report, "合成样例");

                    var store = new CardStore();
                    var card = store.Cards.FirstOrDefault(c => c.Uid == "SK-MY7G7STT-ZZBVLW");
                    if (card != null)
                    {
                        report.AppendLine($"真实卡「{card.Title}」blocks={card.Blocks.Count}");
                        RenderDocReport(Views.MarkdownDoc.Build(card.Blocks, 260), "markdown-doc-card.png", report, "真实卡");
                    }
                    else report.AppendLine("没找到 SK-MY7G7STT-ZZBVLW 这张卡");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "markdown-doc-test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：状态值归一化 + 两张表的状态选项（不碰飞书，纯离线）
        // 自测：应用身份（tenant token）权限体检 + 状态选项收敛
        if (e.Args.Contains("--bitable-perm-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var settings = Services.AppSettings.Load();
                    var app = settings.FeishuBitableAppToken.Trim();
                    var official = settings.FeishuBitableTableId.Trim();
                    var pending = settings.FeishuBitablePendingTableId.Trim();

                    var (appTok, appErr) = await Services.FeishuBitable.EnsureAppTokenAsync(settings);
                    report.AppendLine("① 应用身份 token: " + (appTok.Length > 0 ? "取到（长度 " + appTok.Length + "）" : "失败：" + appErr));

                    var (tok, terr) = await Services.FeishuBitable.EnsureTokenAsync(settings);
                    report.AppendLine("② 本次实际使用的身份: " + Services.FeishuBitable.LastTokenKind +
                                      (tok.Length == 0 ? "（取令牌失败：" + terr + "）" : ""));

                    if (appTok.Length > 0)
                    {
                        var (rdoc, rerr) = await Services.FeishuBitable.ProbeReadAsync(settings, appTok, official);
                        report.AppendLine("③ 应用身份读正式表: " + (rdoc ? "可以" : "不行（" + rerr + "）"));
                        var (fok, ferr, fields) = await Services.FeishuBitable.ProbeFieldsAsync(settings, appTok, official);
                        report.AppendLine("④ 应用身份读字段: " + (fok ? "可以，共 " + fields + " 列" : "不行（" + ferr + "）"));
                    }

                    if (pending.Length > 0)
                    {
                        var (_, n1, e1) = await Services.FeishuBitable.AlignStateOptionsAsync(settings, tok, official, Services.FeishuBitable.OfficialStates);
                        report.AppendLine("⑤ 正式表状态选项: " + (n1.Length > 0 ? n1 : (e1.Length > 0 ? "失败：" + e1 : "本来就干净，没动")));
                        var (_, n2, e2) = await Services.FeishuBitable.AlignStateOptionsAsync(settings, tok, pending, Services.FeishuBitable.PendingStates);
                        report.AppendLine("⑥ 待校验表状态选项: " + (n2.Length > 0 ? n2 : (e2.Length > 0 ? "失败：" + e2 : "本来就干净，没动")));

                        var (st1, se1) = await Services.FeishuBitable.StateOptionsAsync(settings, tok, official);
                        var (st2, se2) = await Services.FeishuBitable.StateOptionsAsync(settings, tok, pending);
                        report.AppendLine("⑦ 收敛后正式表选项: " + (se1.Length > 0 ? "读失败：" + se1 : string.Join(" / ", st1)));
                        report.AppendLine("   收敛后待校验表选项: " + (se2.Length > 0 ? "读失败：" + se2 : string.Join(" / ", st2)));
                    }

                    var tres = await Services.FeishuBitable.TestAsync(settings);
                    report.AppendLine("⑧ 连接测试: " + (tres.Ok ? "OK" : "失败：" + tres.Error));
                    report.AppendLine("   Note: " + tres.Note);
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    report.AppendLine("PERM-TEST-DONE");
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "perm-test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--bitable-state-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    static System.Text.Json.JsonElement Fields(string state)
                    {
                        var json = state.Length == 0
                            ? "{}"
                            : "{\"状态\":[{\"text\":" + System.Text.Json.JsonSerializer.Serialize(state) + ",\"type\":\"text\"}]}";
                        return System.Text.Json.JsonDocument.Parse(json).RootElement;
                    }

                    var cases = new[]
                    {
                        "正常", "已删除", "删除", "已删除 ", " 已删除 ", "\u3000已删除", "已删除\u3000",
                        "待校验", "待更新", "已退回", "退回", "已通过", ""
                    };
                    report.AppendLine("输入\t归一化后\t判删除\t判退回");
                    foreach (var c in cases)
                    {
                        var st = Services.FeishuBitable.StateOf(Fields(c));
                        report.AppendLine(
                            $"[{c.Replace("\u3000", "<全角空格>")}]\t[{st}]\t{Services.FeishuBitable.IsDeletedState(st)}\t{Services.FeishuBitable.IsRejectedState(st)}");
                    }
                    report.AppendLine();
                    report.AppendLine("正式表状态选项：" + string.Join(" / ", Services.FeishuBitable.OfficialStates));
                    report.AppendLine("待校验表状态选项：" + string.Join(" / ", Services.FeishuBitable.PendingStates));
                    report.AppendLine("并集（文档用）：" + string.Join(" / ", Services.FeishuBitable.CanonicalStates));
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "state-test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：富文本包里到底有没有图片（诊断用）
        if (e.Args.Contains("--rich-probe"))
        {
            // 可选参数：卡片码或标题关键词；不传就挑一张「富文本 + 带图」的卡
            var richProbeAt = Array.IndexOf(e.Args, "--rich-probe");
            var probeKey = richProbeAt + 1 < e.Args.Length && !e.Args[richProbeAt + 1].StartsWith("--")
                ? e.Args[richProbeAt + 1] : "";
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var store = new CardStore();
                    var targets = probeKey.Length > 0
                        ? store.Cards.Where(c => c.Uid == probeKey || c.Title.Contains(probeKey)).ToList()
                        : store.Cards.Where(c => c.TypeIsRich && c.HasImage).Take(2).ToList();
                    report.AppendLine("命中卡片 " + targets.Count);
                    foreach (var c in targets)
                    {
                        report.AppendLine("── " + c.Title + " uid=" + c.Uid);
                        report.AppendLine("   Blocks=" + c.Blocks.Count + " [" + string.Join(",", c.Blocks.Select(b => b.Type)) + "]");
                        report.AppendLine("   RichXaml 长度=" + c.RichXaml.Length + " TypeIsRich=" + c.TypeIsRich + " HasImage=" + c.HasImage);
                        var ins = Services.RichTextConverter.Inspect(c.RichXaml);
                        File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "rich-probe-doc.xaml"), ins.Xaml);
                        report.AppendLine("   包内条目: " + (ins.Entries.Length == 0 ? "(空)" : ins.Entries));
                        report.AppendLine("   Document.xaml 长度=" + ins.Xaml.Length + " 前 600 字: " + (ins.Xaml.Length > 600 ? ins.Xaml.Substring(0, 600) : ins.Xaml));
                        var tmp = Path.Combine(Path.GetTempPath(), "richprobe-" + Guid.NewGuid().ToString("N"));
                        var (paras, images) = Services.FeishuCardJson.ParseRich(c.RichXaml, tmp);
                        report.AppendLine($"   ParseRich: 段落={paras.Count} 图片={images.Count}");
                        foreach (var p in paras.Take(3))
                            report.AppendLine("     段落: " + string.Join("|", p.runs.Select(r => r.t + (r.b ? "(b)" : ""))));
                        foreach (var img in images) { report.AppendLine("     图片: " + img.Path + $" ({img.W}x{img.H})"); var du = Services.FeishuMedia.ToInlineDataUrl(img.Path, 40000); report.AppendLine("     压成内嵌: " + du.Length + " 字符（" + (du.Length > 0 ? "装得下" : "装不下") + "）"); }
                        var doc = Services.FeishuCardJson.Build(c, tmp);
                        report.AppendLine("   Build: type=" + doc.type + " blocks=" + doc.blocks.Count + " rich=" + (doc.rich?.Count ?? 0));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "rich-probe.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：搜索性能（大量卡片时逐字输入/删除的耗时）
        if (e.Args.Contains("--search-bench"))
        {
            var idx = Array.IndexOf(e.Args, "--search-bench");
            var n = 600;
            if (idx >= 0 && idx + 1 < e.Args.Length && int.TryParse(e.Args[idx + 1], out var parsed)) n = Math.Clamp(parsed, 20, 5000);
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await RunSearchBenchAsync(mw, n); }
                catch (Exception ex) { Log("search-bench 失败: " + ex); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：Load 时是否把旧版遗留键（含明文 Cookie）从文件里清掉
        if (e.Args.Contains("--settings-load-check"))
        {
            var report = new System.Text.StringBuilder();
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "settings.json");
            try
            {
                var before = File.ReadAllText(file);
                report.AppendLine("① 加载前含 FeishuCookiePlain = " + before.Contains("\"FeishuCookiePlain\""));
                report.AppendLine("② 加载前含 FeishuUserToken = " + before.Contains("\"FeishuUserToken\""));
                report.AppendLine("③ 加载前含明文探针 = " + before.Contains("PROBE_SECRET_123"));
                var st = Services.AppSettings.Load();
                var after = File.ReadAllText(file);
                report.AppendLine("④ 加载后含 FeishuCookiePlain = " + after.Contains("\"FeishuCookiePlain\""));
                report.AppendLine("⑤ 加载后含 FeishuUserToken = " + after.Contains("\"FeishuUserToken\""));
                report.AppendLine("⑥ 加载后含明文探针 = " + after.Contains("PROBE_SECRET_123"));
                report.AppendLine("⑦ AppId 仍在 = " + after.Contains("\"FeishuAppId\""));
                report.AppendLine("⑧ 正式表 id 仍在 = " + after.Contains("\"FeishuBitableTableId\""));
                report.AppendLine("⑨ 内存里 Cookie 长度 = " + st.FeishuCookiePlain.Length);
            }
            catch (Exception ex) { report.AppendLine("异常: " + ex); }
            finally
            {
                report.AppendLine("LOAD-CHECK-DONE");
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "settings-load-check.txt"), report.ToString());
            }
            Current.Shutdown();
            return;
        }
        // 自测：settings.json 落盘形态（Cookie 只存密文、旧键不再回来），跑完还原原文件
        if (e.Args.Contains("--settings-save-check"))
        {
            var report = new System.Text.StringBuilder();
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "settings.json");
            var original = File.Exists(file) ? File.ReadAllText(file) : "";
            try
            {
                var st = Services.AppSettings.Load();
                report.AppendLine("① Load 完成");
                st.SetFeishuCookie("session=PROBE_SECRET_123; probe=1");
                st.Save();
                var after = File.ReadAllText(file);
                report.AppendLine("② 文件里含明文探针 = " + after.Contains("PROBE_SECRET_123"));
                report.AppendLine("③ 含 FeishuCookiePlain 键 = " + after.Contains("\"FeishuCookiePlain\""));
                report.AppendLine("④ 含 FeishuUserToken 键 = " + after.Contains("\"FeishuUserToken\""));
                report.AppendLine("⑤ FeishuCookie 是 dpapi 密文 = " + System.Text.RegularExpressions.Regex.IsMatch(after, "\"FeishuCookie\"\\s*:\\s*\"dpapi:"));
                report.AppendLine("⑥ 含 FeishuAppSecret 键 = " + after.Contains("\"FeishuAppSecret\""));
                report.AppendLine("⑦ 字段数 = " + System.Text.Json.JsonDocument.Parse(after).RootElement.EnumerateObject().Count());
            }
            catch (Exception ex) { report.AppendLine("异常: " + ex); }
            finally
            {
                if (original.Length > 0) File.WriteAllText(file, original);
                report.AppendLine("⑧ 已还原原文件");
                report.AppendLine("SAVE-CHECK-DONE");
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "settings-save-check.txt"), report.ToString());
            }
            Current.Shutdown();
            return;
        }
        if (e.Args.Contains("--weblogin-test"))
        {
            RunWebLoginTest();
            return;
        }
        // 自测：真实打开飞书网页登录窗（不 Demo），只验证 WebView2 起得来、Cookie 读得到、能拼成请求头
        if (e.Args.Contains("--weblogin-cookie-probe"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var tenant = string.IsNullOrWhiteSpace(mw.Settings.FeishuTenant) ? "feishu.cn" : mw.Settings.FeishuTenant;
                    var host = Views.WebLoginWindow.NormalizeHost(tenant);
                    Views.WebLoginWindow.DemoMode = false;
                    var win = new Views.WebLoginWindow(tenant) { Left = 60, Top = 40, Topmost = true };
                    win.Show();
                    await Task.Delay(14000);
                    report.AppendLine("host=" + host);
                    var web = win.WebHost;
                    if (web.CoreWebView2 == null)
                    {
                        report.AppendLine("CoreWebView2 未初始化：" + (Views.WebLoginWindow.LastError ?? ""));
                    }
                    else
                    {
                        var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync($"https://{host}/");
                        report.AppendLine("cookie 条数=" + cookies.Count);
                        foreach (var ck in cookies.Take(20))
                            report.AppendLine("  " + ck.Name + " len=" + ((ck.Value ?? "").Length) + " httpOnly=" + ck.IsHttpOnly);
                        report.AppendLine("含会话 cookie=" + Views.WebLoginWindow.HasSessionCookie(cookies));
                        report.AppendLine("拼出的 Cookie 头长度=" + Views.WebLoginWindow.BuildCookieHeader(cookies).Length);
                    }
                    var page = await win.CapturePagePngAsync();
                    CaptureWindowWithWeb(win, web, page, Path.Combine(Directory.GetCurrentDirectory(), "shot_weblogin_live.png"));
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    report.AppendLine("PROBE-DONE");
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "weblogin-probe.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        if (e.Args.Contains("--demo-weblogin"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    Views.WebLoginWindow.DemoMode = true;
                    var win = new Views.WebLoginWindow("oyb8x9vrsv.feishu.cn") { Left = 60, Top = 40, Topmost = true };
                    win.Show();
                    await Task.Delay(12000);
                    win.DemoFill("session=demosecret; _csrf_token=demo; passport_web_did=demo");
                    await Task.Delay(2000);
                    var page = await win.CapturePagePngAsync();
                    CaptureWindowWithWeb(win, win.WebHost, page, Path.Combine(Directory.GetCurrentDirectory(), "shot_weblogin.png"));
                }
                catch (Exception ex) { Log("扫码登录截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        if (e.Args.Contains("--demo-connector"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    win.OpenConnectorPage();
                    await Task.Delay(900);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_connector.png"));
                }
                catch (Exception ex) { Log("连接器页截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        if (e.Args.Contains("--demo-settings-data"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    win.OpenDataPage();
                    await Task.Delay(900);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_data.png"));
                }
                catch (Exception ex) { Log("数据页截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测：设置 7 页 + 切主题后导航/悬浮球颜色（v1.2.20），输出 theme_switch_test.txt
        if (e.Args.Contains("--theme-switch-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() => RunThemeSwitchTest(mw)),
                System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 演示：切强调色后悬浮球跟着变色（紫 / 蓝各一张），输出 shot_balloon_purple.png / shot_balloon_blue.png
        if (e.Args.Contains("--demo-balloon-theme"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.Settings.ShowBalloon = true;
                    Services.Theme.Apply(Services.Theme.Purple);
                    mw.ShowBalloon();
                    await Task.Delay(900);
                    var balloon = Current.Windows.OfType<Views.BalloonWindow>().FirstOrDefault();
                    if (balloon != null)
                        CaptureWindow(balloon, Path.Combine(Directory.GetCurrentDirectory(), "shot_balloon_purple.png"));
                    Log("悬浮球(速卡紫) 底色=" + BalloonColorOf(balloon));
                    Services.Theme.Apply(Services.Theme.Blue);
                    await Task.Delay(800);
                    if (balloon != null)
                        CaptureWindow(balloon, Path.Combine(Directory.GetCurrentDirectory(), "shot_balloon_blue.png"));
                    Log("悬浮球(Win11 蓝) 底色=" + BalloonColorOf(balloon));
                }
                catch (Exception ex) { Log("悬浮球主题截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置全部 7 页逐页截图，输出 shot_settings_p0..p6.png（v1.2.20 版式核对）
        if (e.Args.Contains("--demo-settings-pages"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    await Task.Delay(800);
                    for (var i = 0; i < 7; i++)
                    {
                        win.OpenPageByIndex(i);
                        await Task.Delay(650);
                        CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), $"shot_settings_p{i}.png"));
                    }
                }
                catch (Exception ex) { Log("设置页逐页截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：同步预览窗口（假数据），输出 shot_sync_preview.png
        if (e.Args.Contains("--demo-sync-preview"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var sample = new List<Services.FeishuBitable.ChangeItem>
                    {
                        new() { Kind = "new", RecordId = "recA1", Code = "SK-LZ8F3Q-7K2M9X", Title = "知识库：发票抬头怎么改", Cat1 = "财务", Cat2 = "发票", When = DateTime.Now.AddHours(-2) },
                        new() { Kind = "new", RecordId = "recA2", Code = "SK-LZ8F40-3P8Q1D", Title = "VPN 连不上时的排查顺序（含客户端重装步骤）", Cat1 = "IT软件", Cat2 = "网络", When = DateTime.Now.AddHours(-5) },
                        new() { Kind = "update", RecordId = "recA3", Code = "SK-LZ8F41-9WQ2BE", Title = "会议室预订规则", Cat1 = "行政", Cat2 = "会议室", When = DateTime.Now.AddDays(-1) },
                        new() { Kind = "new", RecordId = "recA4", Code = "SK-LZ8F42-5RT7YU", Title = "新员工入职材料清单", Cat1 = "人力", Cat2 = "入职", Cat3 = "材料", When = DateTime.Now.AddDays(-2) },
                        new() { Kind = "remove", RecordId = "recA5", Code = "SK-LZ8F43-2MK9PL", Title = "作废：旧版报销单下载地址", Cat1 = "财务", Cat2 = "报销", When = DateTime.Now.AddDays(-3) }
                    };
                    var win = new Views.SyncPreviewWindow(sample, mw.Store, mw) { Left = 60, Top = 60, Topmost = true };
                    win.Show();
                    await Task.Delay(800);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_preview.png"));
                }
                catch (Exception ex) { Log("同步预览截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-连接器页滚到「多维表格同步」，输出 shot_settings_sync.png
        if (e.Args.Contains("--demo-sync-card"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    win.OpenConnectorPage();
                    await Task.Delay(700);
                    win.ScrollTo(640);
                    await Task.Delay(500);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_sync.png"));
                    win.ScrollToCookieCard();
                    await Task.Delay(500);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_cookie.png"));
                }
                catch (Exception ex) { Log("同步卡截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-通用页滚到「搜索」分组，输出 shot_settings_ocr.png
        if (e.Args.Contains("--demo-settings-ocr"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var win = new Views.SettingsWindow(mw.Settings, mw) { Left = 40, Top = 40, Topmost = true };
                    win.Show();
                    win.OpenSearchPage();
                    await Task.Delay(800);
                    CaptureWindow(win, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_ocr.png"));
                }
                catch (Exception ex) { Log("设置页截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：往 CHATSNIPPET_DB 指向的空库写入三张不同层级的卡片，用于校验「移动到分类」的层级显示
        if (e.Args.Contains("--menu-seed"))
        {
            try
            {
                var dbEnv = Environment.GetEnvironmentVariable("CHATSNIPPET_DB");
                if (string.IsNullOrWhiteSpace(dbEnv))
                {
                    Log("menu-seed 需要先设置 CHATSNIPPET_DB 指向临时库");
                }
                else
                {
                    var store = new CardStore(dbEnv, seedIfEmpty: false);
                    foreach (var old in store.Cards.ToList()) store.Delete(old.Id);
                    store.Save(new Card
                    {
                        Title = "只有一级分类的卡", Cat1 = "行政",
                        Blocks = { new ContentBlock { Type = "text", Content = "卡内只有一级分类" } }
                    });
                    store.Save(new Card
                    {
                        Title = "带二级分类的卡", Cat1 = "财务", Cat2 = "报销",
                        Blocks = { new ContentBlock { Type = "text", Content = "卡内写到二级分类" } }
                    });
                    store.Save(new Card
                    {
                        Title = "带三级分类的卡", Cat1 = "财务", Cat2 = "报销", Cat3 = "差旅",
                        Blocks = { new ContentBlock { Type = "text", Content = "卡内写到三级分类" } }
                    });
                    Log($"menu-seed 完成，共 {store.Cards.Count} 张");
                }
            }
            catch (Exception ex) { Log("menu-seed 失败: " + ex); }
            Current.Shutdown();
            return;
        }

        // 演示：逐张打开「移动到分类」，核对所有卡片都能看到完整三级分类树
        if (e.Args.Contains("--demo-card-menu-depth"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    panel?.DemoResetList();
                    await Task.Delay(400);
                    for (var i = 0; i < 3; i++)
                    {
                        var info = panel?.DemoOpenCardMenu(i, true) ?? "FAIL 无面板";
                        await Task.Delay(450);
                        lines.Add(info);
                        if (i == 0)
                        {
                            await Task.Delay(300);
                            var cap1 = panel?.DemoCaptureMenu(
                                Path.Combine(Directory.GetCurrentDirectory(), "shot_card_menu_level1.png"),
                                Path.Combine(Directory.GetCurrentDirectory(), "shot_card_move_level1.png"));
                            lines.Add("截图(一级[]) " + cap1);
                        }
                        if (i == 2)
                        {
                            await Task.Delay(300);
                            var cap3 = panel?.DemoCaptureMenu(
                                Path.Combine(Directory.GetCurrentDirectory(), "shot_card_menu_level3.png"),
                                Path.Combine(Directory.GetCurrentDirectory(), "shot_card_move_level3.png"));
                            lines.Add("截图(三级[]) " + cap3);
                        }
                        panel?.DemoCloseCardMenu();
                        await Task.Delay(250);
                    }
                }
                catch (Exception ex) { lines.Add("FAIL 异常: " + ex); }
                finally
                {
                    var outPath = Path.Combine(Path.GetDirectoryName(LogPath)!, "card_menu_depth_test.txt");
                    File.WriteAllText(outPath, string.Join("\n", lines) + "\n");
                    Log("菜单层级诊断: " + lines.Count + " 条");
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：卡片右键菜单（含「移动到分类」子菜单），整屏截图
        if (e.Args.Contains("--demo-card-menu"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    panel?.DemoResetList();
                    await Task.Delay(500);
                    var info = panel?.DemoOpenCardMenu(0, e.Args.Contains("--with-move")) ?? "FAIL 无面板";
                    Log("卡片菜单诊断: " + info);
                    await Task.Delay(1100);
                    CaptureScreen(Path.Combine(Directory.GetCurrentDirectory(),
                        e.Args.Contains("--with-move") ? "shot_card_menu_move.png" : "shot_card_menu.png"));
                    panel?.DemoCloseCardMenu();
                }
                catch (Exception ex) { Log("卡片菜单演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：卡片右键菜单的数据行为（复制为新卡片/移动分类/删除），不依赖界面
        if (e.Args.Contains("--card-menu-test"))
        {
            RunCardMenuTest();
            return;
        }

        // 演示：主面板干净态（清空搜索/筛选），输出 shot_promo_panel.png
        if (e.Args.Contains("--demo-panel-clean"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    panel?.DemoResetList();
                    await Task.Delay(700);
                    if (panel != null) CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_promo_panel.png"));
                }
                catch (Exception ex) { Log("干净面板截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测：新建卡片后能否立刻出现在面板列表里（复现"保存了但列表不刷新"）
        if (e.Args.Contains("--e2e-newcard"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    var dirty = panel?.DemoDirtyFilters(); // 先弄成"有搜索词 + 有分类筛选"的脏状态
                    await Task.Delay(400);
                    mw.OpenEditor(null);
                    await Task.Delay(1000);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) { Log("e2e-newcard FAIL 编辑器没打开"); return; }
                    var created = editor.TestFillAndSave("自测新建卡片", "新建后应当立刻出现在列表里", "示例");
                    await Task.Delay(1400);
                    var check = panel?.DemoCheckCard(created?.Id ?? 0);
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "newcard_test.txt"),
                        $"创建 id={created?.Id}\n脏状态：{dirty}\n保存后：{check}\n");
                    if (created is { Id: > 0 }) mw.Store.Delete(created.Id); // 清理，不污染真实数据
                }
                catch (Exception ex) { Log("e2e-newcard 失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测：面板反复关闭/重开时悬浮球不崩（对应"VisualTarget 的根 Visual 不能具有父级"崩溃）
        // 自测：悬浮球显隐开关 + 始终置顶（v1.2.9），输出 balloon_topmost_test.txt
        if (e.Args.Contains("--balloon-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                var orig = mw.Settings.ShowBalloon;
                Window? rival = null;
                try
                {
                    mw.Settings.ShowBalloon = true;
                    mw.Settings.Save();
                    mw.ApplyBalloonSetting(true);
                    await Task.Delay(900);
                    lines.Add(mw.HasBalloon ? "PASS 设置开启后悬浮球出现" : "FAIL 设置开启后没有悬浮球");

                    var bw = Application.Current.Windows.OfType<ChatSnippet.Views.BalloonWindow>().FirstOrDefault();
                    lines.Add(bw is { Topmost: true } ? "PASS 悬浮球窗口 Topmost=true" : "FAIL 悬浮球 Topmost 未开启");
                    var hwnd = bw == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(bw).Handle;
                    var ex = hwnd == IntPtr.Zero ? 0 : GetWindowLongW(hwnd, -20);
                    lines.Add((ex & 0x8) != 0 ? "PASS 扩展样式含 WS_EX_TOPMOST" : $"FAIL 缺 WS_EX_TOPMOST（ex=0x{ex:X}）");

                    // 造一个抢在最前的置顶窗口，之后悬浮球应被重新压回最上层
                    rival = new Window
                    {
                        Width = 90,
                        Height = 90,
                        Left = 160,
                        Top = 160,
                        Topmost = true,
                        WindowStyle = WindowStyle.None,
                        ShowInTaskbar = false,
                        Background = System.Windows.Media.Brushes.OrangeRed
                    };
                    rival.Show();
                    await Task.Delay(200);
                    var rivalHwnd = new System.Windows.Interop.WindowInteropHelper(rival).Handle;
                    SetWindowPos(rivalHwnd, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
                    await Task.Delay(2600);
                    // 只看抢位窗口是否还压在悬浮球上面（系统不可见辅助窗口 ForegroundStaging/IME 等不算）
                    var rivalAbove = false;
                    var probe = hwnd;
                    for (var i = 0; i < 80 && probe != IntPtr.Zero; i++)
                    {
                        probe = GetWindow(probe, 3 /*GW_HWNDPREV*/);
                        if (probe == IntPtr.Zero) break;
                        if (probe == rivalHwnd) { rivalAbove = true; break; }
                    }
                    lines.Add(rivalAbove
                        ? "FAIL 抢位窗口仍在悬浮球上方"
                        : "PASS 被抢位后 2.6 秒内悬浮球回到抢位窗口之上");

                    // 关掉开关：悬浮球应立即消失，且后续调用不再弹
                    mw.Settings.ShowBalloon = false;
                    mw.Settings.Save();
                    mw.ApplyBalloonSetting(false);
                    await Task.Delay(500);
                    lines.Add(mw.HasBalloon ? "FAIL 关闭开关后悬浮球还在" : "PASS 关闭开关后悬浮球消失");
                    mw.ShowBalloon();
                    await Task.Delay(600);
                    lines.Add(mw.HasBalloon ? "FAIL 关闭后仍被弹出来" : "PASS 关闭后不再弹出");

                    // 再打开：立刻回来
                    mw.Settings.ShowBalloon = true;
                    mw.Settings.Save();
                    mw.ApplyBalloonSetting(true);
                    await Task.Delay(800);
                    lines.Add(mw.HasBalloon ? "PASS 重新开启后悬浮球回来" : "FAIL 重新开启没有出现");
                }
                catch (Exception ex2) { lines.Add("FAIL 异常 " + ex2); }
                finally
                {
                    try { rival?.Close(); } catch { }
                    mw.Settings.ShowBalloon = orig;
                    mw.Settings.Save();
                    mw.ApplyBalloonSetting(orig);
                    lines.Add("INFO 已还原显示悬浮球=" + orig);
                    try { File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "balloon_topmost_test.txt"), lines, System.Text.Encoding.UTF8); } catch { }
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        if (e.Args.Contains("--e2e-balloon"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var log = new System.Text.StringBuilder();
                try
                {
                    var panel = mw.DemoShowPanel();
                    for (var i = 1; i <= 6; i++)
                    {
                        await Task.Delay(600);
                        panel?.HideSearch();          // 关面板 → 弹悬浮球
                        await Task.Delay(600);
                        log.AppendLine($"第{i}轮：面板可见={panel?.IsVisible} 悬浮球可见={mw.HasBalloon}");
                        mw.OpenPanelFromBalloon();    // 双击球重新打开面板
                    }
                    await Task.Delay(500);
                    log.AppendLine("结果 OK 连续 6 轮关闭/重开无崩溃");
                }
                catch (Exception ex) { log.AppendLine("结果 FAIL " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "balloon_test.txt"), log.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测：「忽略的应用」进程选择器端到端（勾选 → 保存 → 设置 → 监听器名单），输出 ignore_test.txt
        if (e.Args.Contains("--ignore-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                var orig = mw.Settings.ClipIgnoreApps;
                try
                {
                    var (win, read) = ChatSnippet.Views.IgnoreAppsWindow.BuildForDemo(mw, "");
                    win.Show();
                    await Task.Delay(600);

                    var rows = ChatSnippet.Views.IgnoreAppsWindow.DemoRows;
                    lines.Add(rows.Count > 0 ? $"PASS 枚举到进程行数 {rows.Count}" : "FAIL 进程列表为空");
                    var icons = ChatSnippet.Views.IgnoreAppsWindow.DemoIconCount;
                    lines.Add(icons > 0 ? $"PASS 取到程序图标 {icons} 个（其余走首字母占位）" : "FAIL 一个图标都没取到");

                    var pick = rows.Where(r => r.Exe.Equals("pixpin.exe", StringComparison.OrdinalIgnoreCase)
                                            || r.Exe.Equals("telegram.exe", StringComparison.OrdinalIgnoreCase))
                                   .ToList();
                    if (pick.Count == 0) pick = rows.Take(2).ToList();
                    foreach (var r in rows) r.Toggle.IsChecked = false;
                    foreach (var r in pick) r.Toggle.IsChecked = true;

                    var save = ChatSnippet.Views.IgnoreAppsWindow.DemoSave!;
                    save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, save));
                    await Task.Delay(300);

                    var got = read();
                    var expectNames = pick.Select(r => r.Exe).ToList();
                    var gotNames = (got ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    lines.Add(gotNames.Count == expectNames.Count && expectNames.All(n => gotNames.Contains(n))
                        ? $"PASS 回写名单 {got}"
                        : $"FAIL 回写名单 {got} 期望 {string.Join(", ", expectNames)}");

                    mw.Settings.ClipIgnoreApps = got ?? "";
                    mw.Settings.Save();
                    ChatSnippet.App.ApplyClipSettings(mw.Settings);
                    lines.Add(expectNames.All(n => ChatSnippet.Services.ClipWatcher.IgnoredApps.Contains(n))
                        ? "PASS 监听器名单已同步 " + string.Join(", ", ChatSnippet.Services.ClipWatcher.IgnoredApps)
                        : "FAIL 监听器名单未同步 " + string.Join(", ", ChatSnippet.Services.ClipWatcher.IgnoredApps));
                    lines.Add(ChatSnippet.Services.ClipWatcher.IgnoredApps.Contains("PIXPIN.EXE") || !expectNames.Any(n => n.Equals("pixpin.exe", StringComparison.OrdinalIgnoreCase))
                        ? "PASS 名单大小写不敏感"
                        : "FAIL 名单大小写敏感");

                    // 打开窗口再点取消，确认名单不被改动
                    var (win2, read2) = ChatSnippet.Views.IgnoreAppsWindow.BuildForDemo(mw, got ?? "");
                    win2.Show();
                    await Task.Delay(400);
                    win2.Close();
                    lines.Add(read2() == null ? "PASS 取消不改名单" : "FAIL 取消返回了 " + read2());

                    try { win.Close(); } catch { }
                }
                catch (Exception ex) { lines.Add("FAIL 异常 " + ex.Message); }
                finally
                {
                    mw.Settings.ClipIgnoreApps = orig;
                    mw.Settings.Save();
                    ChatSnippet.App.ApplyClipSettings(mw.Settings);
                    lines.Add("INFO 已还原名单：" + (orig.Length == 0 ? "（空）" : orig));
                    try
                    {
                        File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "ignore_test.txt"), lines, System.Text.Encoding.UTF8);
                    }
                    catch { }
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：「忽略的应用」进程选择器，输出 shot_ignore_apps.png
        if (e.Args.Contains("--demo-ignore-apps"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var (win, _) = ChatSnippet.Views.IgnoreAppsWindow.BuildForDemo(mw, mw.Settings.ClipIgnoreApps);
                    win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    win.Show();
                    await Task.Delay(1200);
                    var path = Path.Combine(Directory.GetCurrentDirectory(), "shot_ignore_apps.png");
                    CaptureWindow(win, path);
                    win.Close();
                }
                catch (Exception ex) { Log("忽略应用选择器演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：阅读模式阅览框（--demo-reader 卡片 / --demo-reader-clip 剪切板记录），输出 shot_read_viewer.png
        if (e.Args.Contains("--demo-reader") || e.Args.Contains("--demo-reader-clip"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(900);
                    mw.ApplyReadMode(true);
                    if (panel == null) { Log("阅览框演示：面板未打开"); return; }

                    System.Windows.Window win;
                    if (e.Args.Contains("--demo-reader-clip"))
                    {
                        var store = new ChatSnippet.Services.ClipStore(ChatSnippet.Services.ClipStore.DefaultPath);
                        var items = store.Query(null, 80);
                        var item = items.FirstOrDefault(x => x.Kind == "rich")
                                   ?? items.FirstOrDefault(x => x.Kind == "image")
                                   ?? items.FirstOrDefault();
                        if (item == null) { Log("阅览框演示：剪切板库为空"); return; }
                        win = ChatSnippet.Views.ReadViewerWindow.ShowClip(panel, item,
                            copy: () => Task.FromResult(true),
                            paste: _ => { });
                    }
                    else
                    {
                        var card = mw.Store.Cards.FirstOrDefault(c => c.IsRich && c.HasImage)
                                   ?? mw.Store.Cards.FirstOrDefault(c => c.IsRich)
                                   ?? mw.Store.Cards.FirstOrDefault();
                        if (card == null) { Log("阅览框演示：没有卡片"); return; }
                        win = ChatSnippet.Views.ReadViewerWindow.ShowCard(panel, card,
                            copy: () => Task.FromResult(true),
                            paste: card.IsRich ? _ => { } : null,
                            edit: _ => { });
                    }

                    await Task.Delay(1300);
                    var path = Path.Combine(Directory.GetCurrentDirectory(), "shot_read_viewer.png");
                    CaptureWindow(win, path);
                    win.Close();
                }
                catch (Exception ex) { Log("阅读模式阅览框演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测：阅读模式（--read-test）：双击不再复制、双击开阅览框、阅览框复制可用，输出 read_mode_test.txt
        if (e.Args.Contains("--fav-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await RunFavTestAsync(mw); }
                catch (Exception ex) { Log("fav-test 失败: " + ex); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--search-window-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await RunSearchWindowTestAsync(mw); }
                catch (Exception ex) { Log("search-window-test 失败: " + ex); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--search-page-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await RunSearchPageTestAsync(mw); }
                catch (Exception ex) { Log("search-page-test 失败: " + ex); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--read-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var lines = new List<string>();
                var orig = mw.Settings.ReadMode;
                string ClipText()
                {
                    try { return System.Windows.Clipboard.GetText() ?? ""; } catch { return ""; }
                }
                try
                {
                    mw.Settings.ReadMode = true;
                    mw.Settings.Save();
                    mw.ApplyReadMode(true);
                    lines.Add(ChatSnippet.Services.AppSettings.Load().ReadMode
                        ? "PASS 开关写进 settings.json" : "FAIL 开关没保存");

                    var panel = mw.DemoShowPanel();
                    await Task.Delay(900);
                    if (panel == null) { lines.Add("FAIL 面板没打开"); return; }
                    lines.Add(panel.ReadMode ? "PASS 面板进入阅读模式" : "FAIL 面板没进阅读模式");

                    ChatSnippet.Services.ClipboardService.SetTextWithRetry("READMODE_SENTINEL_CARD");
                    await Task.Delay(300);

                    var card = panel.DemoCardAt(0);
                    var fired = panel.DemoDoubleClickCard(0);
                    await Task.Delay(900);
                    lines.Add(fired ? "PASS 触发卡片双击" : "FAIL 没有卡片可双击");
                    lines.Add(ClipText() == "READMODE_SENTINEL_CARD"
                        ? "PASS 阅读模式下双击不再复制" : "FAIL 双击改写了剪贴板：" + ClipText());

                    var vwin = ChatSnippet.Views.ReadViewerWindow.LastShown;
                    lines.Add(vwin is { IsVisible: true } ? "PASS 双击打开了阅览框" : "FAIL 阅览框没打开");

                    var copyBtn = ChatSnippet.Views.ReadViewerWindow.DemoCopyButton;
                    lines.Add(copyBtn != null ? "PASS 阅览框底部有复制按钮" : "FAIL 阅览框没有复制按钮");
                    if (copyBtn != null)
                    {
                        copyBtn.RaiseEvent(new System.Windows.RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        await Task.Delay(1000);
                        var after = ClipText();
                        lines.Add(after.Length > 0 && after != "READMODE_SENTINEL_CARD"
                            ? "PASS 阅览框「复制」写入了内容" : "FAIL 阅览框复制没生效");
                        if (card != null && after.Contains(card.Title))
                            lines.Add("PASS 复制内容与卡片一致（" + card.Title + "）");
                    }

                    var bodyOk = vwin?.Content is System.Windows.DependencyObject root
                        && (FindChild<System.Windows.Controls.FlowDocumentScrollViewer>(root) != null
                            || FindChild<System.Windows.Controls.TextBox>(root) != null);
                    lines.Add(bodyOk ? "PASS 正文是只读控件（FlowDocumentScrollViewer / 只读 TextBox）" : "FAIL 正文控件异常");

                    try { vwin?.Close(); } catch { }

                    // 剪切板记录：同样双击打开阅览框、不复制
                    var clipStore = new ChatSnippet.Services.ClipStore(ChatSnippet.Services.ClipStore.DefaultPath);
                    if (clipStore.Stats().Count == 0)
                    {
                        lines.Add("INFO 剪切板库为空，跳过记录双击检查");
                    }
                    else
                    {
                        var p2 = mw.DemoShowPanel();
                        await Task.Delay(600);
                        lines.Add(p2 == null ? "FAIL 面板没重开" : p2.DemoClipView(clipStore));
                        await Task.Delay(600);
                        ChatSnippet.Services.ClipboardService.SetTextWithRetry("READMODE_SENTINEL_CLIP");
                        await Task.Delay(300);
                        var fired2 = p2 != null && p2.DemoDoubleClickClip(0);
                        await Task.Delay(900);
                        lines.Add(fired2 ? "PASS 触发剪切板双击" : "FAIL 剪切板列表没有记录");
                        lines.Add(ClipText() == "READMODE_SENTINEL_CLIP"
                            ? "PASS 剪切板双击不复制（阅读模式）" : "FAIL 剪切板双击仍在复制");
                        var vwin2 = ChatSnippet.Views.ReadViewerWindow.LastShown;
                        lines.Add(vwin2 is { IsVisible: true } ? "PASS 剪切板双击打开阅览框" : "FAIL 剪切板阅览框没打开");
                        try { vwin2?.Close(); } catch { }
                    }
                }
                catch (Exception ex) { lines.Add("FAIL 异常 " + ex.Message); }
                finally
                {
                    mw.Settings.ReadMode = orig;
                    mw.Settings.Save();
                    mw.ApplyReadMode(orig);
                    lines.Add("INFO 已还原阅读模式：" + (orig ? "开" : "关"));
                    try
                    {
                        File.WriteAllLines(Path.Combine(Directory.GetCurrentDirectory(), "read_mode_test.txt"),
                            lines, System.Text.Encoding.UTF8);
                    }
                    catch { }
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：指定类型筛选（--demo-type text|rich|fav），输出 shot_type_<tag>.png 与 type_filter.txt
        if (e.Args.Contains("--demo-type"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var tag = "text";
                    for (var i = 0; i < e.Args.Length - 1; i++)
                        if (e.Args[i] == "--demo-type") tag = e.Args[i + 1];
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    var text = panel?.DemoTypeFilter(tag) ?? "FAIL 无面板";
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "type_filter.txt"), text);
                    await Task.Delay(600);
                    if (panel != null) CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), $"shot_type_{tag}.png"));
                }
                catch (Exception ex) { Log("类型筛选演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：主搜索面板，截图核对列表与导航样式
        // 自测：同步进行中的视觉反馈（按钮换配色 + 搜索框里「正在同步中」），截两张图对比
        // 自测（v1.2.59）：首页「批量上传」按钮走的那条路——统计待上传 → 实际上传 → 回读待上传数
        if (e.Args.Contains("--panel-upload-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(600);
                    int Waiting() => mw.Store.Cards.Count(c => !c.SourceId.StartsWith("rec", StringComparison.Ordinal));
                    var before = Waiting();
                    if (panel == null) { Log("PANEL-UPLOAD-TEST-FAIL 无面板"); return; }
                    var text = await mw.UploadAllToFeishuAsync(autoConfirm: true);
                    await Task.Delay(400);
                    var after = Waiting();
                    Log($"PANEL-UPLOAD-TEST waiting {before}->{after} 文案={text}");
                    Console.WriteLine($"PANEL-UPLOAD-TEST waiting {before}->{after} {text}");
                }
                catch (Exception ex) { Log("批量上传自测失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测（v1.2.58）：真跑一次「到点检查」——只拉元信息算差量，不下图片、不写本地库，验证红点状态
        if (e.Args.Contains("--sync-check-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var before = mw.Store.Cards.Count;
                    var wasEnabled = mw.Settings.FeishuSyncEnabled;
                    mw.Settings.FeishuSyncEnabled = true;   // 检查只在开了定时检查时跑，自测临时打开
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    await mw.CheckFeishuUpdatesAsync();
                    sw.Stop();
                    mw.Settings.FeishuSyncEnabled = wasEnabled;
                    var after = mw.Store.Cards.Count;
                    Log($"SYNC-CHECK-TEST pending={mw.HasPendingSyncForTest} cards {before}->{after} 耗时 {sw.ElapsedMilliseconds} ms");
                    Console.WriteLine($"SYNC-CHECK-TEST pending={mw.HasPendingSyncForTest} cards {before}->{after} {sw.ElapsedMilliseconds}ms");
                }
                catch (Exception ex) { Log("到点检查自测失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测（v1.2.58）：定时检查发现更新 → 面板同步图标标红 + 右上红点，点击后清掉
        if (e.Args.Contains("--demo-sync-pending"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(900);
                    if (panel == null) { Log("PENDING-TEST-FAIL 无面板"); return; }
                    panel.ShowSyncBtnForTest();
                    panel.ShowSyncPending(true);
                    await Task.Delay(300);
                    // 面板可能在首次刷新后把按钮又折叠回去，截图前再强行显示一次
                    panel.ShowSyncBtnForTest();
                    panel.ShowSyncPending(true);
                    await Task.Delay(500);
                    CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_pending.png"));
                    var tag1 = panel.SyncBtnTagForTest;
                    var flag1 = panel.SyncPendingForTest;
                    var dot1 = panel.SyncDotStateForTest();
                    // 忙碌态不应把红点冲掉
                    panel.SetSyncBusy(true);
                    await Task.Delay(400);
                    var tag2 = panel.SyncBtnTagForTest;
                    panel.SetSyncBusy(false);
                    await Task.Delay(300);
                    var tag3 = panel.SyncBtnTagForTest;
                    panel.ShowSyncPending(false);
                    await Task.Delay(300);
                    CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_clear.png"));
                    var tag4 = panel.SyncBtnTagForTest;
                    var ok = tag1 == "pending" && flag1 && dot1.Contains("dot=Visible") && tag2 == "busy" && tag3 == "pending" && tag4 != "pending";
                    Log($"PENDING-TEST-{(ok ? "PASS" : "FAIL")} tag1={tag1} flag={flag1} {dot1} busyTag={tag2} afterBusy={tag3} cleared={tag4}");
                }
                catch (Exception ex) { Log("红点演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--demo-sync-busy"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(900);
                    if (panel != null)
                    {
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_idle.png"));
                        panel.SetSyncBusy(true);
                        await Task.Delay(700);
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_busy.png"));
                        panel.SetSyncBusy(false);
                        await Task.Delay(400);
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_done.png"));
                    }
                }
                catch (Exception ex) { Log("同步状态演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：真跑一次同步（走 MainWindow → 面板的接线），同步中截一张、结束后截一张
        if (e.Args.Contains("--demo-sync-live"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(700);
                    if (panel != null) CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_live_idle.png"));
                    // 同步在跑的时候抓一张：能抓到就说明按钮/文字确实是同步期间的状态
                    var task = mw.RunFeishuSyncAsync(quiet: true);
                    await Task.Delay(450);
                    if (panel != null)
                    {
                        var hintVisible = panel.SyncBusyHintForTest;
                        report.AppendLine($"同步中：顶部提示可见={hintVisible} 按钮标记={panel.SyncBtnTagForTest}");
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_live_busy.png"));
                    }
                    await task;
                    report.AppendLine($"await 结束时 _syncing={mw.SyncingForTest}");
                    await Task.Delay(500);
                    if (panel != null)
                    {
                        report.AppendLine($"同步结束：顶部提示可见={panel.SyncBusyHintForTest} 按钮标记={panel.SyncBtnTagForTest}");
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_sync_live_done.png"));
                    }
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "sync-live.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：主界面宽度适配（卡片列数 / 折叠导航时窗口跟着收），输出 shot_layout_*.png
        if (e.Args.Contains("--demo-layout"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                var dir = Directory.GetCurrentDirectory();
                // 面板失焦会自动隐藏，握手前先把它叫回到前台，否则 RenderTargetBitmap 抓到的是空白
                async Task Snap(ChatSnippet.Views.SearchPanel p, string name)
                {
                    mw.DemoShowPanel();
                    p.Activate();
                    await Task.Delay(260);
                    CaptureWindow(p, Path.Combine(dir, name));
                }
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(1000);
                    if (panel == null) { report.AppendLine("面板没开，LAYOUT-TEST-FAIL"); return; }

                    panel.ApplyNavCollapsed(false, save: false);
                    panel.Width = 940;
                    await Task.Delay(800);
                    report.AppendLine($"宽940展开：窗口={panel.ActualWidth:0} 列表={panel.ListWidthForTest:0} 卡片={panel.ListCardWidthForTest:0} 列={panel.ListCardColsForTest}");
                    await Snap(panel, "shot_layout_wide_open.png");

                    panel.Width = 560;
                    await Task.Delay(800);
                    var fits = panel.ListCardWidthForTest + 12 <= panel.ListWidthForTest + 1;
                    report.AppendLine($"宽560展开：窗口={panel.ActualWidth:0} 列表={panel.ListWidthForTest:0} 卡片={panel.ListCardWidthForTest:0} 列={panel.ListCardColsForTest} 不溢出={fits}");
                    await Snap(panel, "shot_layout_narrow_open.png");

                    panel.Width = 940;
                    await Task.Delay(700);
                    var listBefore = panel.ListWidthForTest;
                    var winBefore = panel.ActualWidth;
                    panel.ApplyNavCollapsed(true, save: false);
                    await Task.Delay(800);
                    report.AppendLine($"宽940收起：窗口 {winBefore:0}→{panel.ActualWidth:0} 列表 {listBefore:0}→{panel.ListWidthForTest:0} 卡片={panel.ListCardWidthForTest:0} 列={panel.ListCardColsForTest}");
                    await Snap(panel, "shot_layout_wide_collapsed.png");

                    panel.Width = 380;
                    await Task.Delay(800);
                    report.AppendLine($"宽380收起：窗口={panel.ActualWidth:0} 列表={panel.ListWidthForTest:0} 卡片={panel.ListCardWidthForTest:0}");
                    await Snap(panel, "shot_layout_min_collapsed.png");

                    panel.ApplyNavCollapsed(false, save: false);
                    await Task.Delay(800);
                    report.AppendLine($"展开回来：窗口={panel.ActualWidth:0} 列表={panel.ListWidthForTest:0} 卡片={panel.ListCardWidthForTest:0}");
                    await Snap(panel, "shot_layout_back_open.png");
                    report.AppendLine("LAYOUT-TEST-DONE");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(dir, "layout_test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测：分类导航折叠 / 展开（截图 + 断言），输出 shot_nav_open.png / shot_nav_collapsed.png
        if (e.Args.Contains("--demo-nav-collapse"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(1000);
                    if (panel == null) { report.AppendLine("面板没开，NAV-TEST-FAIL"); return; }
                    report.AppendLine($"展开态：收着={panel.NavCollapsedForTest} 宽度={panel.NavWidthForTest:0}");
                    CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_nav_open.png"));
                    await Task.Delay(400);

                    panel.ApplyNavCollapsed(true, save: false);
                    await Task.Delay(600);
                    report.AppendLine($"收起后：收着={panel.NavCollapsedForTest} 宽度={panel.NavWidthForTest:0} 展开按钮={panel.NavOpenVisibleForTest}");
                    CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_nav_collapsed.png"));
                    await Task.Delay(400);

                    panel.ApplyNavCollapsed(false, save: false);
                    await Task.Delay(600);
                    report.AppendLine($"再展开：收着={panel.NavCollapsedForTest} 宽度={panel.NavWidthForTest:0} 展开按钮={panel.NavOpenVisibleForTest}");
                    var pass = panel.NavWidthForTest >= 130 && !panel.NavCollapsedForTest;
                    report.AppendLine(pass ? "NAV-TEST-PASS" : "NAV-TEST-FAIL");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "nav_collapse_test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测（v1.2.74）：编辑器与阅读界面的真实图片双击入口，且编辑器拖拽调图能力不回归。
        if (e.Args.Contains("--image-popup-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                var failures = 0;
                void Check(string name, bool ok, string detail = "")
                {
                    if (!ok) failures++;
                    report.AppendLine($"{(ok ? "PASS" : "FAIL")} {name}{(detail.Length > 0 ? "：" + detail : "")}");
                }
                var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_ImagePopup_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(dir);
                    var pixels = new byte[80 * 40 * 3];
                    new Random(1274).NextBytes(pixels);
                    var source = System.Windows.Media.Imaging.BitmapSource.Create(80, 40, 96, 96,
                        System.Windows.Media.PixelFormats.Bgr24, null, pixels, 80 * 3);
                    source.Freeze();
                    var imagePath = Path.Combine(dir, "popup.png");
                    using (var stream = File.Create(imagePath))
                    {
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
                        encoder.Save(stream);
                    }

                    var editorStore = new CardStore(Path.Combine(dir, "editor.db"), seedIfEmpty: false);
                    var editor = new Views.RichCardEditor(editorStore, null);
                    editor.Show();
                    await Task.Delay(350);
                    var resizeResult = await editor.DemoInsertAndResizeImage(source, 320);
                    Check("编辑器：双击改造后仍可拖拽等比调图", resizeResult.StartsWith("PASS", StringComparison.Ordinal), resizeResult);
                    var pasteCaret = await editor.DemoPasteImageCaretAsync(source);
                    Check("编辑器：粘贴图片后光标紧邻图片", pasteCaret.StartsWith("PASS", StringComparison.Ordinal), pasteCaret);
                    var editorPopup = await editor.DemoDoubleClickFirstImageAsync();
                    Check("编辑器：双击图片打开独立窗口", editorPopup.StartsWith("PASS", StringComparison.Ordinal), editorPopup);
                    editor.Close();

                    var card = new Card
                    {
                        Title = "图片弹窗回归",
                        Blocks = { new ContentBlock { Type = "img", Src = imagePath } },
                        PlainText = "图片弹窗回归"
                    };
                    var reader = Views.ReadViewerWindow.ShowCard(mw, card,
                        () => Task.FromResult(true), null, _ => { });
                    await Task.Delay(350);
                    var readPopup = await Views.ReadViewerWindow.DemoDoubleClickFirstImageAsync();
                    Check("阅读界面：正文图片双击打开独立窗口", reader.IsVisible && readPopup.StartsWith("PASS", StringComparison.Ordinal), readPopup);
                    Views.ReadViewerWindow.LastShown?.Close();

                    var clip = new ClipItem { Kind = "image", AssetPath = imagePath, Text = "图片" };
                    reader = Views.ReadViewerWindow.ShowClip(mw, clip,
                        () => Task.FromResult(true), _ => { });
                    await Task.Delay(350);
                    var clipPopup = await Views.ReadViewerWindow.DemoDoubleClickFirstImageAsync();
                    Check("阅读界面：剪贴板图片双击打开独立窗口", reader.IsVisible && clipPopup.StartsWith("PASS", StringComparison.Ordinal), clipPopup);
                    Views.ReadViewerWindow.LastShown?.Close();

                    report.AppendLine($"IMAGE-POPUP-{(failures == 0 ? "PASS" : "FAIL")} failures={failures}");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    foreach (var popup in Current.Windows.OfType<Views.ImageViewerWindow>().ToList()) popup.Close();
                    try { Directory.Delete(dir, true); } catch { }
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "image_popup_test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        // 自测（v1.2.73）：本轮四项修复的核心回归。全程临时库/临时图片，不访问真实正式表。
        if (e.Args.Contains("--fixes-1273-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var report = new System.Text.StringBuilder();
                var failures = 0;
                void Check(string name, bool ok, string detail = "")
                {
                    if (!ok) failures++;
                    report.AppendLine($"{(ok ? "PASS" : "FAIL")} {name}{(detail.Length > 0 ? "：" + detail : "")}");
                }
                var dir = Path.Combine(Path.GetTempPath(), "ChatSnippet_Fixes1273_" + Guid.NewGuid().ToString("N"));
                var tempFiles = new List<string>();
                try
                {
                    Directory.CreateDirectory(dir);
                    var local = new Card
                    {
                        Title = "标题", PlainText = "正文", Cat1 = "甲", Cat2 = "乙", Cat3 = "",
                        UpdatedAt = new DateTime(2026, 12, 31, 10, 0, 0)
                    };
                    var when = local.UpdatedAt;
                    Check("拉取差量：完全一致不重复", !Services.FeishuBitable.ShouldPullForTest(local, when, "标题", "正文", "甲", "乙", ""));
                    Check("拉取差量：同时间纯分类改名能识别", Services.FeishuBitable.ShouldPullForTest(local, when, "标题", "正文", "甲改", "乙", ""));
                    Check("拉取差量：旧时间分类差异也不会漏", Services.FeishuBitable.ShouldPullForTest(local, when.AddHours(-1), "标题", "正文", "甲", "乙改", ""));
                    Check("拉取差量：旧时间正文不覆盖本地", !Services.FeishuBitable.ShouldPullForTest(local, when.AddHours(-1), "标题", "旧正文", "甲", "乙", ""));
                    Check("拉取差量：远端新正文正常识别", Services.FeishuBitable.ShouldPullForTest(local, when.AddHours(1), "标题", "新正文", "甲", "乙", ""));

                    foreach (var old in mw.Store.Cards.ToList()) mw.Store.Delete(old.Id); // 仅清当前 CHATSNIPPET_DB 指向的隔离测试库
                    mw.Store.Save(new Card { Title = "深层分类卡", Cat1 = "财务", Cat2 = "报销", Cat3 = "差旅", Blocks = { new ContentBlock { Type = "text", Content = "深层" } } });
                    mw.Store.Save(new Card { Title = "一级卡", Cat1 = "行政", Blocks = { new ContentBlock { Type = "text", Content = "一级" } } });
                    mw.RefreshCards();
                    var panel = mw.DemoShowPanel();
                    panel?.DemoResetList();
                    await Task.Delay(350);
                    var menu = panel?.DemoOpenCardMenu(1, false) ?? ""; // 列表按标题排序，「深层分类卡」在前，「一级卡」在后
                    Check("移动分类：一级分类卡也显示完整二、三级树",
                        menu.Contains("卡片=「一级卡」") && menu.Contains("行政") && menu.Contains("财务")
                        && menu.Contains("报销") && menu.Contains("差旅"), menu);
                    panel?.DemoCloseCardMenu();
                    panel?.Hide();

                    var desktop = new Rect(-1920, 0, 5760, 1080);
                    Check("悬浮球：主屏位置可用", Views.BalloonWindow.PositionUsableForTest(800, 700, desktop));
                    Check("悬浮球：主屏左侧副屏坐标保留", Views.BalloonWindow.PositionUsableForTest(-1700, 600, desktop));
                    Check("悬浮球：主屏右侧副屏坐标保留", Views.BalloonWindow.PositionUsableForTest(2500, 600, desktop));
                    Check("悬浮球：真正超出虚拟桌面才拦截", !Views.BalloonWindow.PositionUsableForTest(5000, 600, desktop));

                    var fit = Views.ReadViewerWindow.FitImageSizeForTest(1200, 600, 596);
                    Check("阅读排版：缩窄时宽高同比", Math.Abs(fit.Width - 596) < 0.01 && Math.Abs(fit.Height - 298) < 0.01,
                        $"{fit.Width:0.##}×{fit.Height:0.##}");
                    var grow = Views.ReadViewerWindow.FitImageSizeForTest(1200, 600, 1000);
                    Check("阅读排版：窗口变宽可恢复且小图不放大", Math.Abs(grow.Width - 1000) < 0.01 && Math.Abs(grow.Height - 500) < 0.01);
                    var small = Views.ReadViewerWindow.FitImageSizeForTest(300, 150, 596);
                    Check("阅读排版：原始小图保持尺寸", small.Width == 300 && small.Height == 150);

                    // 超过旧 1.2 MB 阈值、但低于飞书 20 MB 上限的 PNG 必须原样返回。
                    var noisePath = Path.Combine(dir, "noise.png");
                    using (var noise = new System.Drawing.Bitmap(800, 600, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    {
                        var rect = new System.Drawing.Rectangle(0, 0, noise.Width, noise.Height);
                        var data = noise.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, noise.PixelFormat);
                        try
                        {
                            var bytes = new byte[Math.Abs(data.Stride) * noise.Height];
                            new Random(1273).NextBytes(bytes);
                            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                        }
                        finally { noise.UnlockBits(data); }
                        noise.Save(noisePath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    var noiseSize = new FileInfo(noisePath).Length;
                    var noiseResult = Services.FeishuMedia.CompressForUpload(noisePath, out var noiseTemp);
                    if (noiseTemp.Length > 0) tempFiles.Add(noiseTemp);
                    Check("上传保真：大于旧阈值的 PNG 不再重压缩", noiseSize > 1_200_000 && noiseResult == noisePath && noiseTemp.Length == 0,
                        $"原始大小={noiseSize}");
                    var inline = Services.FeishuMedia.ToInlineDataUrl(noisePath, 2_000_000);
                    var expectedInline = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(noisePath));
                    Check("正文内嵌：预算充足时保留原始 PNG 字节", inline == expectedInline);

                    var bmpPath = Path.Combine(dir, "pixels.bmp");
                    using (var bmp = new System.Drawing.Bitmap(16, 8))
                    {
                        for (var y = 0; y < bmp.Height; y++)
                        for (var x = 0; x < bmp.Width; x++)
                            bmp.SetPixel(x, y, System.Drawing.Color.FromArgb((x * 17) % 256, (y * 29) % 256, (x * y * 11) % 256));
                        bmp.Save(bmpPath, System.Drawing.Imaging.ImageFormat.Bmp);
                    }
                    var pngResult = Services.FeishuMedia.CompressForUpload(bmpPath, out var pngTemp);
                    if (pngTemp.Length > 0) tempFiles.Add(pngTemp);
                    var lossless = Path.GetExtension(pngResult).Equals(".png", StringComparison.OrdinalIgnoreCase);
                    if (lossless)
                    {
                        using var original = new System.Drawing.Bitmap(bmpPath);
                        using var converted = new System.Drawing.Bitmap(pngResult);
                        lossless = original.Width == converted.Width && original.Height == converted.Height;
                        for (var y = 0; lossless && y < original.Height; y++)
                        for (var x = 0; lossless && x < original.Width; x++)
                            lossless = original.GetPixel(x, y).ToArgb() == converted.GetPixel(x, y).ToArgb();
                    }
                    Check("上传保真：BMP 转 PNG 且逐像素一致", lossless);

                    var pixels = new byte[24];
                    var source = System.Windows.Media.Imaging.BitmapSource.Create(4, 2, 96, 96,
                        System.Windows.Media.PixelFormats.Bgr24, null, pixels, 12);
                    source.Freeze();
                    var editorStore = new CardStore(Path.Combine(dir, "editor.db"), seedIfEmpty: false);
                    var editor = new Views.RichCardEditor(editorStore, null);
                    editor.Show();
                    await Task.Delay(350);
                    var resizeResult = await editor.DemoInsertAndResizeImage(source, 320);
                    Check("编辑器：真实插入后可显示手柄并等比调图", resizeResult.StartsWith("PASS", StringComparison.Ordinal), resizeResult);
                    editor.Close();
                    report.AppendLine($"FIXES-1273-{(failures == 0 ? "PASS" : "FAIL")} failures={failures}");
                }
                catch (Exception ex) { report.AppendLine("异常: " + ex); }
                finally
                {
                    foreach (var file in tempFiles.Distinct())
                    {
                        try { if (File.Exists(file)) File.Delete(file); } catch { }
                    }
                    try { Directory.Delete(dir, true); } catch { }
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "fixes_1273_test.txt"), report.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.Args.Contains("--demo-panel"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(900);
                    if (panel != null) CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_panel.png"));
                }
                catch (Exception ex) { Log("面板演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 自测辅助：把「当前系统剪贴板」采集进临时库并报告类型。
        // 配合外部程序写入图片，用来单独验证图片链路（CF_DIB→PNG），不受本进程写剪贴板能力影响。
        if (e.Args.Contains("--clip-probe"))
        {
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "cs_clipprobe");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                var store = new Services.ClipStore(Path.Combine(dir, "probe.db"));
                var ok = Services.ClipWatcher.CaptureCurrent(store);
                var rows = store.Query("", 5);
                var line = ok && rows.Count > 0
                    ? $"OK kind={rows[0].Kind} size={rows[0].SizeText} " +
                      $"asset={(rows[0].AssetPath.Length > 0 && File.Exists(rows[0].AssetPath) ? "存在" : "-")} " +
                      $"wh={rows[0].Width}x{rows[0].Height}"
                    : "FAIL 未采到内容";
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "clip_probe.txt"), line);
            }
            catch (Exception ex) { Log("clip-probe 失败: " + ex); }
            Current.Shutdown();
            return;
        }

        // 自测：剪切板历史（存储 + 真实剪贴板链路）
        if (e.Args.Contains("--clip-test"))
        {
            try { RunClipTest(); }
            catch (Exception ex) { Log("clip-test 失败: " + ex); }
            Current.Shutdown();
            return;
        }

        // 演示：面板「剪切板」视图（临时库，不碰用户数据），输出 shot_clip_panel.png
        if (e.Args.Contains("--demo-clip"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var dir = Path.Combine(Path.GetTempPath(), "cs_clipdemo");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    Directory.CreateDirectory(dir);
                    var clipStore = new Services.ClipStore(Path.Combine(dir, "clipboard.db"));
                    SeedClipDemo(clipStore);
                    var panel = mw.DemoShowPanel();
                    await Task.Delay(600);
                    Log("demo-clip " + panel?.DemoClipView(clipStore));
                    await Task.Delay(700);
                    if (panel != null)
                        CaptureWindow(panel, Path.Combine(Directory.GetCurrentDirectory(), "shot_clip_panel.png"));
                }
                catch (Exception ex) { Log("剪切板面板演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-通用页「剪贴板」分组，输出 shot_settings_clip.png
        if (e.Args.Contains("--demo-settings-clip"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.OpenSettings();
                    var settings = Current.Windows.OfType<Views.SettingsWindow>().FirstOrDefault();
                    if (settings == null) return;
                    settings.Topmost = true;
                    settings.Activate();
                    await Task.Delay(700);
                    var offIdx = Array.IndexOf(e.Args, "--demo-settings-clip");
                    var off = offIdx + 1 < e.Args.Length && double.TryParse(e.Args[offIdx + 1], out var ov) ? ov : 0;
                    settings.OpenClipboardPage();
                    await Task.Delay(500);
                    settings.ScrollTo(off);
                    await Task.Delay(400);
                    CaptureWindow(settings, Path.Combine(Directory.GetCurrentDirectory(), "shot_settings_clip.png"));
                }
                catch (Exception ex) { Log("剪贴板设置截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：卡片类型判定（真格式 vs 只存了 XamlPackage），输出 type_stat.txt
        if (e.Args.Contains("--type-stat"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    mw.Store.Reload();
                    var cards = mw.Store.Cards.ToList();
                    var rich = cards.Where(c => c.TypeIsRich).ToList();
                    var img = cards.Where(c => !c.TypeIsRich && c.HasImage).ToList();
                    var plainCards = cards.Where(c => !c.TypeIsRich && !c.HasImage).ToList();
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"卡片总数 {cards.Count}｜富文本(真格式) {rich.Count}｜图片 {img.Count}｜纯文本 {plainCards.Count}");
                    sb.AppendLine($"旧判据(有 RichXaml 就算富文本)：富文本 {cards.Count(c => c.IsRich)}｜纯文本 {cards.Count(c => !c.IsRich)}");
                    sb.AppendLine();
                    var groups = new (string Label, List<ChatSnippet.Card> Items)[]
                    {
                        ("纯文本样例", plainCards), ("富文本样例", rich), ("图片样例", img)
                    };
                    foreach (var (label, list) in groups)
                    {
                        sb.AppendLine($"--- {label}（{list.Count}）---");
                        foreach (var c in list.Take(3))
                        {
                            var (formatted, xaml, _) = Services.RichTextConverter.Inspect(c.RichXaml);
                            sb.AppendLine($"id={c.Id}｜标题={c.Title}｜TypeLabel={c.TypeLabel}｜真格式={formatted}｜XamlLen={xaml.Length}");
                            var one = System.Text.RegularExpressions.Regex.Replace(xaml, "\\s+", " ");
                            sb.AppendLine("  " + (one.Length > 320 ? one[..320] : one));
                        }
                        sb.AppendLine();
                    }
                    File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "type_stat.txt"), sb.ToString());
                }
                catch (Exception ex) { Log("类型统计失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：设置-关于页，截图核对界面上显示的版本号
        if (e.Args.Contains("--demo-about"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.OpenSettings();
                    var settings = Current.Windows.OfType<Views.SettingsWindow>().FirstOrDefault();
                    if (settings == null) return;
                    settings.OpenAboutPage();
                    settings.Topmost = true;
                    settings.Activate();
                    await Task.Delay(700);
                    CaptureWindow(settings, Path.Combine(Directory.GetCurrentDirectory(), "shot_about.png"));
                }
                catch (Exception ex) { Log("关于页演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：导出指定标题关键词卡片的 RichXaml / RTF / HTML，不依赖剪贴板
        var dumpIdx = Array.IndexOf(e.Args, "--dump-card");
        if (dumpIdx >= 0 && dumpIdx + 1 < e.Args.Length)
        {
            try
            {
                var kw = e.Args[dumpIdx + 1];
                var store = new CardStore();
                var card = store.Search("").FirstOrDefault(c =>
                    c.Title.Contains(kw, StringComparison.OrdinalIgnoreCase));
                if (card == null) { Log($"dump 未找到卡片: {kw}"); }
                else
                {
                    var dir = Path.GetDirectoryName(LogPath)!;
                    File.WriteAllText(Path.Combine(dir, "dump_rich.xaml"), card.RichXaml ?? "(null)");
                    var doc = Services.RichTextConverter.Deserialize(card.RichXaml);
                    if (doc != null)
                    {
                        File.WriteAllText(Path.Combine(dir, "dump.rtf"), Services.RichTextConverter.ToRtf(doc));
                        File.WriteAllText(Path.Combine(dir, "dump.cfhtml"), Services.HtmlConverter.ToCfHtml(doc));
                        File.WriteAllText(Path.Combine(dir, "dump_render.html"),
                            "<html><head><meta charset=\"utf-8\"></head><body>" + Services.HtmlConverter.ToHtmlFragment(doc) + "</body></html>");
                    }
                    Log($"dump 完成: {card.Title} richLen={card.RichXaml?.Length ?? 0}");
                }
            }
            catch (Exception ex) { Log("dump 失败: " + ex); }
        }

        // 演示：追加一张图文混排富文本卡（dotnet run -- --demo-rich 或 ChatSnippet.exe --demo-rich）
        if (e.Args.Contains("--demo-rich"))
        {
            try { mw.SeedRichDemo(); Log("富文本文档卡已追加"); }
            catch (Exception ex) { Log("富文本卡追加失败: " + ex); }
        }

        // 自测：直接复制演示卡到剪贴板并写诊断日志
        if (e.Args.Contains("--self-test"))
        {
            try
            {
                mw.SeedRichDemo();
                var card = mw.LastDemoCard;
                if (card != null)
                {
                    // 离线诊断：导出 RTF / HTML 到日志目录，不依赖剪贴板
                    var dir = Path.GetDirectoryName(LogPath)!;
                    var doc2 = Services.RichTextConverter.Deserialize(card.RichXaml);
                    if (doc2 != null)
                    {
                        File.WriteAllText(Path.Combine(dir, "selftest.rtf"), Services.RichTextConverter.ToRtf(doc2));
                        File.WriteAllText(Path.Combine(dir, "selftest.cfhtml"), Services.HtmlConverter.ToCfHtml(doc2));
                        File.WriteAllText(Path.Combine(dir, "selftest_render.html"),
                            "<html><head><meta charset=\"utf-8\"></head><body>" + Services.HtmlConverter.ToHtmlFragment(doc2) + "</body></html>");
                        Log("自测诊断文件已导出");
                    }
                    Services.ClipboardService.CopyRich(card);
                    Log("自测复制已执行: " + card.Title);
                }
            }
            catch (Exception ex) { Log("自测失败: " + ex); }
        }

        // 自测：编辑器新格式功能（链接插入/删除线/引用）不依赖 UI 交互
        if (e.Args.Contains("--fmt-test"))
        {
            try
            {
                var rtb = new System.Windows.Controls.RichTextBox
                {
                    Document = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")))
                };
                var caret = rtb.CaretPosition;
                caret.InsertTextInRun("示例链接");
                var end = caret.GetPositionAtOffset(4);
                var link = new System.Windows.Documents.Hyperlink(caret, end)
                { NavigateUri = new Uri("https://example.com") };
                var para = (System.Windows.Documents.Paragraph)rtb.Document.Blocks.FirstBlock;
                Log("fmt-test 链接插入: " + (para.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any() ? "OK" : "FAIL")
                    + $" | inlines={string.Join(",", para.Inlines.Select(i => i.GetType().Name))}");

                rtb.SelectAll();
                rtb.Selection.ApplyPropertyValue(System.Windows.Documents.Inline.TextDecorationsProperty,
                    System.Windows.TextDecorations.Strikethrough);
                bool HasStrike(System.Windows.Documents.InlineCollection inls)
                {
                    foreach (var i in inls)
                    {
                        if (i is System.Windows.Documents.Run r && r.TextDecorations != null &&
                            r.TextDecorations.Any(d => d.Location == System.Windows.TextDecorationLocation.Strikethrough))
                            return true;
                        if (i is System.Windows.Documents.Span s && HasStrike(s.Inlines)) return true;
                    }
                    return false;
                }
                Log("fmt-test 删除线: " + (HasStrike(para.Inlines) ? "OK" : "FAIL"));

                para.BorderThickness = new Thickness(3, 0, 0, 0);
                para.BorderBrush = System.Windows.Media.Brushes.LightGray;
                para.Padding = new Thickness(8, 4, 8, 4);
                Log("fmt-test 引用属性: " + (para.BorderThickness.Left == 3 ? "OK" : "FAIL"));
            }
            catch (Exception ex) { Log("fmt-test 失败: " + ex); }
        }

        // 自测：离屏渲染富文本预览长图并保存 PNG（不依赖面板与剪贴板）
        if (e.Args.Contains("--preview-test") || e.Args.Contains("--preview-test-imported"))
        {
            try
            {
                var imported = e.Args.Contains("--preview-test-imported");
                var card = new CardStore().Search("").FirstOrDefault(c => imported
                    ? !string.IsNullOrWhiteSpace(c.SourceId) && c.Title.Contains("纯文本")
                    : c.Title.Contains("活动通知"));
                if (card != null)
                {
                    var img = Views.CardDocConverter.Render(card) as System.Windows.Media.Imaging.BitmapSource;
                    if (img == null) { Log("preview-test 渲染为 null"); }
                    else
                    {
                        var outPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview_test.png");
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                        using (var fs = System.IO.File.Create(outPath)) enc.Save(fs);
                        Log($"preview-test 已保存 {outPath} 像素={img.PixelWidth}x{img.PixelHeight} dpi={img.DpiY} DIP高={img.Height / (img.DpiY / 96):F0}");
                    }
                }
                else Log("preview-test 未找到演示卡");
            }
            catch (Exception ex) { Log("preview-test 失败: " + ex); }
        }

        // 自测：分段队列拆段诊断
        if (e.Args.Contains("--seg-test"))
        {
            try
            {
                mw.SeedRichDemo();
                var card = mw.LastDemoCard;
                if (card != null)
                {
                    var segs = Services.PasteQueue.Build(card);
                    Log($"seg-test 共 {segs.Count} 段");
                    for (var i = 0; i < segs.Count; i++)
                    {
                        var s = segs[i];
                        var preview = s.Plain.Length > 40 ? s.Plain[..40] : s.Plain;
                        Log($"  段{i + 1}: image={s.IsImage} plainLen={s.Plain.Length} png={s.PngBytes?.Length ?? 0} text={preview}");
                    }
                }
            }
            catch (Exception ex) { Log("seg-test 失败: " + ex); }
        }

        // 演示：空白编辑器，不写入演示卡片，供真实点击与首次输入回归测试
        if (e.Args.Contains("--demo-editor-clean"))
        {
            try { mw.OpenEditor(null); }
            catch (Exception ex) { Log("空白编辑器演示失败: " + ex); }
        }

        // 演示：直接打开富文本编辑器（用于查看/截图）
        if (e.Args.Contains("--demo-editor"))
        {
            try { mw.SeedRichDemo(); mw.OpenEditor(mw.LastDemoCard); }
            catch (Exception ex) { Log("编辑器演示失败: " + ex); }
        }

        // 自测：打开已有卡片的编辑器并截图，核对「更新于 yyyy-MM-dd HH:mm」这一行
        if (e.Args.Contains("--demo-editor-time"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.SeedRichDemo();
                    mw.OpenEditor(mw.LastDemoCard);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) { Log("编辑器时间截图：窗口没开"); return; }
                    await Task.Delay(900);
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_editor_time.png"));
                }
                catch (Exception ex) { Log("编辑器时间截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：宣传用编辑器截图（富文本标题 + 列表 + 超链接），输出 shot_promo_editor.png
        if (e.Args.Contains("--demo-editor-promo"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    editor.TitleBox.Text = "本周六社区活动安排";
                    var doc = new System.Windows.Documents.FlowDocument();
                    var head = new System.Windows.Documents.Paragraph();
                    head.Inlines.Add(new System.Windows.Documents.Run("时间地点与报名方式")
                    { FontWeight = FontWeights.Bold, FontSize = 15 });
                    doc.Blocks.Add(head);
                    var body = new System.Windows.Documents.Paragraph();
                    body.Inlines.Add(new System.Windows.Documents.Run("时间：周六 14:00—17:00　地点：社区活动中心 3 楼"));
                    doc.Blocks.Add(body);
                    foreach (var item in new[] { "旧物交换：带上闲置物品现场登记", "免费维修：小家电、雨伞、自行车", "亲子手工：材料现场领取" })
                    {
                        var li = new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(item))
                        { Margin = new Thickness(0, 2, 0, 2) };
                        li.Inlines.InsertBefore(li.Inlines.FirstInline, new System.Windows.Documents.Run("• "));
                        doc.Blocks.Add(li);
                    }
                    var sign = new System.Windows.Documents.Paragraph();
                    sign.Inlines.Add(new System.Windows.Documents.Run("报名入口："));
                    sign.Inlines.Add(new System.Windows.Documents.Hyperlink(
                        new System.Windows.Documents.Run("社区活动报名页"))
                    { NavigateUri = new Uri("https://example.com") });
                    doc.Blocks.Add(sign);
                    editor.EditorBox.Document = doc;
                    await Task.Delay(700);
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_promo_editor.png"));
                }
                catch (Exception ex) { Log("宣传编辑器截图失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：超链接插入（行内/行首）后截图
        if (e.Args.Contains("--demo-link"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    editor.TitleBox.Text = "超链接演示";
                    var doc = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("活动通知已经发出，报名入口放在这一行文字后面：")));
                    doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("点击报名入口查看详情（行首插入）")));
                    editor.EditorBox.Document = doc;

                    var p1 = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p1.ContentEnd.GetPositionAtOffset(-1)!, p1.ContentEnd.GetPositionAtOffset(-1)!);
                    editor.InsertLinkCore("报名页面", "https://example.com");

                    var p2 = (System.Windows.Documents.Paragraph)doc.Blocks.LastBlock;
                    var start = p2.ContentStart;
                    editor.EditorBox.Selection.Select(start, start);
                    editor.InsertLinkCore("【入口】", "https://example.com/party/");

                    await Task.Delay(600);
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_link_fixed.png"));
                }
                catch (Exception ex) { Log("链接演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 演示：代码块编辑框（先截浮层，再插入后截图）
        if (e.Args.Contains("--demo-code"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    editor.TitleBox.Text = "代码块演示";
                    editor.EditorBox.Document = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("下面这段用来查大日志文件：")));
                    editor.OpenCodeComposer();
                    editor.LangBox.SelectedIndex = 2; // PowerShell
                    editor.CodeBox.Text = "Get-ChildItem -Path C:\\Logs -Filter *.log |\n    Where-Object { $_.Length -gt 10MB } |\n    Sort-Object LastWriteTime -Descending";
                    editor.CodeBox.CaretIndex = editor.CodeBox.Text.Length;
                    await Task.Delay(700);
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_code_composer.png"));
                    var demoCode = editor.CodeBox.Text;
                    editor.CloseCodeComposer();
                    editor.InsertCodeBlockCore(demoCode, "PowerShell");
                    await Task.Delay(500);
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_code_block.png"));
                }
                catch (Exception ex) { Log("代码块演示失败: " + ex); }
                finally { Current.Shutdown(); }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        // 演示：真实键盘输入验证格式首字立即生效（点 B 后用 SendInput 打真实按键）
        if (e.Args.Contains("--demo-fmt"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    editor.TitleBox.Text = "格式首字演示";
                    var doc = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
                    editor.EditorBox.Document = doc;
                    var p = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    editor.Topmost = true;
                    editor.Activate();
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                    void EnsureFocus()
                    {
                        SetForegroundWindow(hwnd);
                        editor.Activate();
                        editor.EditorBox.Focus();
                    }
                    var clicks = typeof(Views.RichCardEditor).GetMethod("Bold_Click",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    void ClickBtn(System.Windows.Controls.Button b)
                        => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    string ParaText(System.Windows.Documents.Paragraph para)
                        => new System.Windows.Documents.TextRange(para.ContentStart, para.ContentEnd).Text;
                    // 真实按键注入；万一窗口没拿到前台，重试一次
                    async Task TypeReal(System.Windows.Documents.Paragraph para, string text)
                    {
                        var before = ParaText(para).Length;
                        for (var i = 0; i < 3; i++)
                        {
                            EnsureFocus();
                            await Task.Delay(300);
                            SendUnicodeText(text);
                            await Task.Delay(500);
                            if (ParaText(para).Length > before) return;
                            sb.AppendLine($"  （第 {i + 1} 次真键盘注入未落到编辑器，重试）");
                        }
                    }
                    EnsureFocus();
                    await Task.Delay(1000);
                    sb.AppendLine($"[焦点] 窗口激活={editor.IsActive} 编辑器有焦点={editor.EditorBox.IsKeyboardFocusWithin}");

                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(150);
                    await TypeReal(p, "第一句加粗");
                    sb.AppendLine($"[真键盘-加粗] 段落文本={ParaText(p)}");

                    // 场景二：段落里已经有文字，光标停在段末再点格式，最容易复现「延迟生效」
                    var p2 = new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("已经写好的这行文字"));
                    doc.Blocks.Add(p2);
                    editor.EditorBox.Selection.Select(p2.ContentEnd, p2.ContentEnd);
                    await Task.Delay(150);
                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(150);
                    await TypeReal(p2, "追加加粗");
                    sb.AppendLine($"[真键盘-段末追加] 段落文本={ParaText(p2)}");

                    ClickBtn(editor.ItalicBtn);
                    await Task.Delay(120);
                    await TypeReal(p2, "斜体字");

                    // 再逐个关掉，用真实按键确认取消后第一个字就不再带格式
                    ClickBtn(editor.ItalicBtn);
                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(120);
                    await TypeReal(p2, "普通");

                    foreach (var para in doc.Blocks.OfType<System.Windows.Documents.Paragraph>())
                    {
                        sb.AppendLine($"段落：{ParaText(para)}");
                        foreach (var r in para.Inlines.OfType<System.Windows.Documents.Run>())
                            sb.AppendLine($"  Run「{r.Text}」 字重={r.FontWeight} 样式={r.FontStyle} 装饰={(r.TextDecorations == null || r.TextDecorations.Count == 0 ? "无" : string.Join(",", r.TextDecorations.Select(d => d.Location)))}");
                    }
                    sb.AppendLine($"[真键盘-加粗] 按钮 Bold={editor.BoldBtn.Tag ?? "off"} Italic={editor.ItalicBtn.Tag ?? "off"}");
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_fmt_typing.png"));
                    sb.AppendLine("DEMO-FMT-DONE");
                }
                catch (Exception ex) { sb.AppendLine("ERROR: " + ex); Log("格式演示失败: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "fmt_typing_demo.txt"), sb.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：组字期间必须挂起格式补写（否则 WPF 组字装饰层 FailFast 闪退），上屏后恢复
        if (e.Args.Contains("--fmt-composing-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(() =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    editor.EditorBox.Document = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
                    var p = (System.Windows.Documents.Paragraph)editor.EditorBox.Document.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    editor.EditorBox.Focus();
                    editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);

                    var t = typeof(Views.RichCardEditor);
                    var composingField = t.GetField("_composing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                    void Click(System.Windows.Controls.Button b)
                        => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    void TypeText(string s)
                    {
                        var e1 = new System.Windows.Input.TextCompositionEventArgs(
                            System.Windows.Input.Keyboard.PrimaryDevice,
                            new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, editor.EditorBox, s))
                        { RoutedEvent = System.Windows.UIElement.TextInputEvent };
                        editor.EditorBox.RaiseEvent(e1);
                        editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    }
                    string RunsText()
                        => string.Join(" + ", p.Inlines.OfType<System.Windows.Documents.Run>().Select(r => $"{r.Text}({r.FontWeight})"));

                    Click(editor.BoldBtn);
                    composingField.SetValue(editor, true); // 假装输入法正在组字
                    TypeText("A");
                    var composingText = new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text;
                    sb.AppendLine($"[组字中] 文本={composingText.TrimEnd('\r', '\n')} Run 分布={RunsText()}（期望组字期间不补格式、更不能崩溃）");

                    composingField.SetValue(editor, false); // 组字上屏
                    TypeText("B");
                    sb.AppendLine($"[上屏后] Run 分布={RunsText()}（期望 A、B 都是 Bold：组字文字上屏后补上格式）");
                    var allBold = p.Inlines.OfType<System.Windows.Documents.Run>().All(r => r.FontWeight == FontWeights.Bold);
                    var composedNormal = composingText.TrimEnd('\r', '\n') == "A";
                    Click(editor.BoldBtn); // 关掉加粗再打一个字，确认组字之后再点也能正常取消
                    TypeText("C");
                    sb.AppendLine($"[关掉后] Run 分布={RunsText()}（期望 C 是 Normal）");
                    var cNormal = p.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text == "C" && r.FontWeight == FontWeights.Normal);
                    sb.AppendLine(composedNormal && allBold && cNormal ? "COMPOSING-TEST-PASS" : "COMPOSING-TEST-FAIL");
                }
                catch (Exception ex) { sb.AppendLine("ERROR: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "fmt_composing_test.txt"), sb.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：点开格式后连续快速输入（含回车换段），复现「界面卡死闪退」
        if (e.Args.Contains("--demo-fmt-stress"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    var doc = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
                    editor.EditorBox.Document = doc;
                    var p = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    editor.Topmost = true;
                    editor.Activate();
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                    SetForegroundWindow(hwnd);
                    editor.EditorBox.Focus();
                    await Task.Delay(600);
                    void ClickBtn(System.Windows.Controls.Button b)
                        => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    sb.AppendLine($"[开始] 焦点={editor.EditorBox.IsKeyboardFocusWithin}");

                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(80);
                    SendUnicodeText("这是一段连续的测试文字用来复现卡死");
                    await Task.Delay(150);
                    sb.AppendLine("[阶段1-加粗连打] 未卡死");

                    SendUnicodeText("\r\n");
                    await Task.Delay(200);
                    sb.AppendLine("[阶段2-回车换段] 未卡死");

                    SendUnicodeText("第二段继续加粗输入");
                    await Task.Delay(150);
                    ClickBtn(editor.ItalicBtn);
                    await Task.Delay(60);
                    SendUnicodeText("斜体紧跟输入");
                    await Task.Delay(150);
                    sb.AppendLine("[阶段3-叠加斜体] 未卡死");

                    ClickBtn(editor.UnderlineBtn);
                    await Task.Delay(60);
                    SendUnicodeText("下划线紧跟");
                    await Task.Delay(150);
                    ClickBtn(editor.StrikeBtn);
                    await Task.Delay(60);
                    SendUnicodeText("删除线紧跟");
                    await Task.Delay(250);
                    sb.AppendLine("[阶段4-下划线删除线] 未卡死");

                    // 再连打一大段，模拟日常长句输入
                    ClickBtn(editor.BoldBtn);
                    ClickBtn(editor.ItalicBtn);
                    ClickBtn(editor.UnderlineBtn);
                    ClickBtn(editor.StrikeBtn);
                    await Task.Delay(80);
                    SendUnicodeText("全部关闭后再输入一段普通文字确认不再带格式");
                    await Task.Delay(300);
                    sb.AppendLine("[阶段5-全部关闭连打] 未卡死");

                    foreach (var para in doc.Blocks.OfType<System.Windows.Documents.Paragraph>())
                    {
                        sb.AppendLine($"段落：{new System.Windows.Documents.TextRange(para.ContentStart, para.ContentEnd).Text}");
                        foreach (var r in para.Inlines.OfType<System.Windows.Documents.Run>())
                            sb.AppendLine($"  Run「{r.Text}」 字重={r.FontWeight} 样式={r.FontStyle} 装饰={(r.TextDecorations == null || r.TextDecorations.Count == 0 ? "无" : string.Join(",", r.TextDecorations.Select(d => d.Location)))}");
                    }
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_fmt_stress.png"));
                    sb.AppendLine("STRESS-OK");
                }
                catch (Exception ex) { sb.AppendLine("ERROR: " + ex); Log("格式压力测试失败: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "fmt_stress_test.txt"), sb.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // 诊断：真实中文输入法（拼音组字上屏）下验证格式首字，复现「用输入法打字才延迟」
        if (e.Args.Contains("--fmt-ime-test"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    var doc = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
                    editor.EditorBox.Document = doc;
                    var p = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    editor.Topmost = true;
                    editor.Activate();
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                    SetForegroundWindow(hwnd);
                    editor.EditorBox.Focus();
                    var imeOk = SwitchToChineseIme(hwnd);
                    // 记录每一次 TextChanged 的细节，判断输入法组字到底产生了什么变化
                    editor.EditorBox.TextChanged += (_, ev) =>
                    {
                        foreach (var c in ev.Changes)
                        {
                            var now = new System.Windows.Documents.TextRange(editor.EditorBox.Document.ContentStart,
                                editor.EditorBox.Document.ContentEnd).Text;
                            sb.AppendLine($"    ·change off={c.Offset} add={c.AddedLength} rem={c.RemovedLength} 文档=「{now}」");
                        }
                    };
                    await Task.Delay(700);
                    sb.AppendLine($"[输入法] 切到中文={imeOk} 有焦点={editor.EditorBox.IsKeyboardFocusWithin}");

                    void Dump(string tag)
                    {
                        sb.AppendLine($"[{tag}] 段落文本={new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text}");
                        foreach (var r in p.Inlines.OfType<System.Windows.Documents.Run>())
                            sb.AppendLine($"    Run「{r.Text}」 字重={r.FontWeight} 样式={r.FontStyle} 装饰={(r.TextDecorations == null || r.TextDecorations.Count == 0 ? "无" : string.Join(",", r.TextDecorations.Select(d => d.Location)))}");
                    }
                    void ClickBtn(System.Windows.Controls.Button b)
                        => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                    // 1) 点加粗后用拼音打「你好」：n i 空格 h a o 空格
                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(200);
                    // 虚拟键偶尔会落到别的窗口：第一词最多重试三次，落进编辑器再继续
                    for (var i = 0; i < 3; i++)
                    {
                        SendVirtualKeys(0x4E, 0x49, 0x20);
                        await Task.Delay(900);
                        if (new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text.TrimEnd('\r', '\n').Length > 0) break;
                        SetForegroundWindow(hwnd);
                        editor.Activate();
                        editor.EditorBox.Focus();
                        await Task.Delay(300);
                        sb.AppendLine($"    （拼音未落进编辑器，第 {i + 1} 次重试）");
                    }
                    Dump("拼音第一词后");
                    SendVirtualKeys(0x48, 0x41, 0x4F, 0x20);
                    await Task.Delay(900);
                    Dump("拼音第二词后");

                    // 2) 关掉加粗再打一个词
                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(200);
                    SendVirtualKeys(0x4E, 0x49, 0x20);
                    await Task.Delay(900);
                    Dump("关闭后拼音词");
                    sb.AppendLine("FMT-IME-TEST-DONE");
                }
                catch (Exception ex) { sb.AppendLine("ERROR: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "fmt_ime_test.txt"), sb.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        // 诊断：中文输入法下点开格式后连续快速打字（含回车换段），复现「卡死闪退」
        if (e.Args.Contains("--demo-fmt-ime-stress"))
        {
            mw.Dispatcher.BeginInvoke(new Action(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    mw.OpenEditor(null);
                    var editor = Current.Windows.OfType<Views.RichCardEditor>().FirstOrDefault();
                    if (editor == null) return;
                    var doc = new System.Windows.Documents.FlowDocument(
                        new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("")));
                    editor.EditorBox.Document = doc;
                    var p = (System.Windows.Documents.Paragraph)doc.Blocks.FirstBlock;
                    editor.EditorBox.Selection.Select(p.ContentStart, p.ContentStart);
                    editor.Topmost = true;
                    editor.Activate();
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(editor).Handle;
                    SetForegroundWindow(hwnd);
                    editor.EditorBox.Focus();
                    var imeOk = SwitchToChineseIme(hwnd);
                    await Task.Delay(600);
                    void ClickBtn(System.Windows.Controls.Button b)
                        => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    sb.AppendLine($"[开始] 中文输入法={imeOk} 焦点={editor.EditorBox.IsKeyboardFocusWithin}");

                    ClickBtn(editor.BoldBtn);
                    await Task.Delay(60);
                    // 你好 / 世界 / 测试，词间只隔 60ms，模拟正常偏快的手速
                    SendVirtualKeys(0x4E, 0x49, 0x48, 0x41, 0x4F, 0x20);
                    await Task.Delay(60);
                    SendVirtualKeys(0x53, 0x48, 0x49, 0x4A, 0x49, 0x20);
                    await Task.Delay(60);
                    SendVirtualKeys(0x43, 0x45, 0x53, 0x48, 0x49, 0x20);
                    await Task.Delay(200);
                    sb.AppendLine("[阶段1-拼音连打] 未卡死");

                    SendVirtualKeys(0x0D); // 回车换段
                    await Task.Delay(150);
                    sb.AppendLine("[阶段2-回车] 未卡死");

                    SendVirtualKeys(0x4E, 0x49, 0x48, 0x41, 0x4F, 0x20);
                    await Task.Delay(60);
                    SendVirtualKeys(0x53, 0x48, 0x49, 0x4A, 0x49, 0x20);
                    await Task.Delay(150);
                    sb.AppendLine("[阶段3-换段后连打] 未卡死");

                    ClickBtn(editor.ItalicBtn);
                    await Task.Delay(50);
                    SendVirtualKeys(0x58, 0x49, 0x45, 0x54, 0x49, 0x20);
                    await Task.Delay(150);
                    ClickBtn(editor.UnderlineBtn);
                    await Task.Delay(50);
                    SendVirtualKeys(0x58, 0x49, 0x41, 0x48, 0x55, 0x41, 0x20);
                    await Task.Delay(150);
                    ClickBtn(editor.StrikeBtn);
                    await Task.Delay(50);
                    SendVirtualKeys(0x53, 0x48, 0x41, 0x4E, 0x43, 0x48, 0x55, 0x20);
                    await Task.Delay(250);
                    sb.AppendLine("[阶段4-叠加格式连打] 未卡死");

                    foreach (var para in doc.Blocks.OfType<System.Windows.Documents.Paragraph>())
                    {
                        sb.AppendLine($"段落：{new System.Windows.Documents.TextRange(para.ContentStart, para.ContentEnd).Text}");
                        foreach (var r in para.Inlines.OfType<System.Windows.Documents.Run>())
                            sb.AppendLine($"  Run「{r.Text}」 字重={r.FontWeight} 样式={r.FontStyle} 装饰={(r.TextDecorations == null || r.TextDecorations.Count == 0 ? "无" : string.Join(",", r.TextDecorations.Select(d => d.Location)))}");
                    }
                    CaptureWindow(editor, Path.Combine(Directory.GetCurrentDirectory(), "shot_fmt_ime_stress.png"));
                    sb.AppendLine("IME-STRESS-OK");
                }
                catch (Exception ex) { sb.AppendLine("ERROR: " + ex); Log("输入法压力测试失败: " + ex); }
                finally
                {
                    File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "ChatSnippet", "fmt_ime_stress.txt"), sb.ToString());
                    Current.Shutdown();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    // ---------- 真实按键注入：验证 WPF 输入链路，而不是只 raise 事件 ----------
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("imm32.dll")]
    private static extern bool ImmSetOpenStatus(IntPtr himc, bool open);

    private const int WM_INPUTLANGCHANGEREQUEST = 0x0050;

    /// <summary>把窗口输入法切到中文（简体）并打开；返回是否成功。</summary>
    private static bool SwitchToChineseIme(IntPtr hwnd)
    {
        var hkl = LoadKeyboardLayout("00000804", 0x00000001 /*KLF_ACTIVATE*/);
        if (hkl == IntPtr.Zero) return false;
        SendMessage(hwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
        var himc = ImmGetContext(hwnd);
        if (himc != IntPtr.Zero) ImmSetOpenStatus(himc, true);
        return true;
    }

    /// <summary>发送真实虚拟键（走输入法，字母会进入组字状态）。</summary>
    private static void SendVirtualKeys(params ushort[] vks)
    {
        var list = new List<INPUT>();
        foreach (var vk in vks)
        {
            list.Add(new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk } } });
            list.Add(new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } } });
        }
        if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public MOUSEINPUT mi;
        [System.Runtime.InteropServices.FieldOffset(0)] public KEYBDINPUT ki;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    /// <summary>以 Unicode 方式注入字符串（等价输入法上屏），走真实 WPF 输入链路。</summary>
    private static void SendUnicodeText(string text)
    {
        var list = new List<INPUT>();
        foreach (var ch in text)
        {
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new INPUTUNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } }
            });
            list.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new INPUTUNION { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
            });
        }
        if (list.Count > 0) SendInput((uint)list.Count, list.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }
}















