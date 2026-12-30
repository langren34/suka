using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatSnippet.Services;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 「测试连接」的结果弹窗：先用一句话给结论（密钥 / 表格链接 / 权限 / 字段），
/// 再逐项列出每一步的结果，最后给出字段核对明细与标准列清单。
/// </summary>
public static class ConnectionTestDialog
{
    /// <summary>自测：窗口显示后自动截图再关闭</summary>
    public static bool Demo { get; set; }

    public static string DemoFile { get; set; } = "shot_conn_test.png";

    private static SolidColorBrush B(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    public static void Show(Window? owner, FeishuBitable.DiagReport report, AppSettings settings)
    {
        var kind = report.Kind;
        var okAll = report.Ok && kind.Length == 0;
        var tone = okAll ? "#067647" : kind == "fields" || kind == "perm" ? "#B54708" : "#B42318";
        var toneBg = okAll ? "#ECFDF3" : kind == "fields" || kind == "perm" ? "#FFFAEB" : "#FEF3F2";

        var win = new Window
        {
            Title = "测试连接",
            Width = 700,
            Height = 700,
            MinWidth = 620,
            MinHeight = 420,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner,
            Background = B("#F5F5FA"),
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(18, 18, 18, 10)
        };
        var root = new StackPanel();

        // ---- 结论横幅 ----
        var banner = new Border
        {
            Background = B(toneBg),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 14, 16, 14)
        };
        var bannerStack = new StackPanel();
        bannerStack.Children.Add(new TextBlock
        {
            Text = (okAll ? "✅ " : kind == "fields" || kind == "perm" ? "⚠️ " : "❌ ") + report.Headline,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = B(tone),
            TextWrapping = TextWrapping.Wrap
        });
        if (report.Verdict.Length > 0)
            bannerStack.Children.Add(new TextBlock
            {
                Text = report.Verdict,
                FontSize = 12.5,
                Foreground = B(tone),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
        if (report.Advice.Length > 0)
            bannerStack.Children.Add(new TextBlock
            {
                Text = "怎么办：" + report.Advice,
                FontSize = 12,
                Foreground = B("#5A6072"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
        banner.Child = bannerStack;
        root.Children.Add(banner);

        // ---- 逐项结果 ----
        root.Children.Add(SectionTitle("逐项检查"));
        foreach (var step in report.Steps)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            row.Children.Add(new TextBlock
            {
                Text = step.Ok ? "✓" : "✗",
                FontSize = 13,
                Width = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = step.Ok ? B("#067647") : B("#B42318")
            });
            var stack = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock
            {
                Text = step.Title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#2A2F3A")
            });
            if (step.Badge.Length > 0)
            {
                var chip = new Border
                {
                    Background = step.Ok ? B("#ECFDF3") : B("#FEF3F2"),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(7, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = step.Badge,
                        FontSize = 10.5,
                        Foreground = step.Ok ? B("#067647") : B("#B42318")
                    }
                };
                head.Children.Add(chip);
            }
            stack.Children.Add(head);
            if (step.Detail.Length > 0)
                stack.Children.Add(new TextBlock
                {
                    Text = step.Detail,
                    FontSize = 11.5,
                    Foreground = B("#6B7280"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            row.Children.Add(stack);
            root.Children.Add(row);
        }

        // ---- 字段明细 ----
        if (report.Tables.Count > 0)
        {
            root.Children.Add(SectionTitle("表的字段"));
            foreach (var t in report.Tables)
            {
                var box = new Border
                {
                    Background = Brushes.White,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var stack = new StackPanel();
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock
                {
                    Text = t.Title,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("#2A2F3A")
                });
                head.Children.Add(new TextBlock
                {
                    Text = t.TableId,
                    FontSize = 11,
                    Foreground = B("#9AA0AE"),
                    Margin = new Thickness(8, 1, 0, 0)
                });
                stack.Children.Add(head);

                if (!t.Reachable)
                    stack.Children.Add(Line("读不了：" + t.Error, "#B42318"));
                else if (!t.FieldsRead)
                    stack.Children.Add(Line("读不到字段列表（" + t.Error + "）：给应用身份开 base:field:read", "#B54708"));
                else
                {
                    stack.Children.Add(Line("共 " + t.Columns + " 列：" + string.Join("、", t.Names), "#6B7280"));
                    if (t.Missing.Count > 0)
                        stack.Children.Add(Line("缺列：" + string.Join("、", t.Missing.Select(m =>
                            m + "（" + FeishuBitable.SpecFields.First(s => s.Name == m).TypeLabel + "）")), "#B42318"));
                    if (t.WrongType.Count > 0)
                        stack.Children.Add(Line("类型不对：" + string.Join("、", t.WrongType), "#B42318"));
                    if (t.Extra.Count > 0)
                        stack.Children.Add(Line("多余（速卡不用，留着不碍事）：" + string.Join("、", t.Extra), "#8A90A0"));
                    foreach (var n in t.StateNotes)
                        stack.Children.Add(Line("状态列：" + n, "#8A90A0"));
                    if (t.Missing.Count == 0 && t.WrongType.Count == 0)
                        stack.Children.Add(Line("标准列齐全，类型正确", "#067647"));
                }
                box.Child = stack;
                root.Children.Add(box);
            }
        }

        if (report.CrossNotes.Count > 0)
        {
            root.Children.Add(SectionTitle("字段核对"));
            foreach (var n in report.CrossNotes)
                root.Children.Add(Line("· " + n, n.StartsWith("两张表的列名一致", StringComparison.Ordinal) || n.StartsWith("列名一致", StringComparison.Ordinal) ? "#067647" : "#B54708"));
        }

        // ---- 标准列清单 ----
        root.Children.Add(SectionTitle("正确的列（名字一字不差，类型照抄）"));
        var specBox = new Border
        {
            Background = Brushes.White,
            BorderBrush = B("#E6E8EF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var specGrid = new Grid();
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        specGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowIndex = 0;
        void SpecRow(string name, string type, string note)
        {
            specGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var nameText = new TextBlock
            {
                Text = name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#2A2F3A"),
                Margin = new Thickness(0, 3, 0, 3)
            };
            Grid.SetRow(nameText, rowIndex);
            Grid.SetColumn(nameText, 0);
            specGrid.Children.Add(nameText);
            var typeText = new TextBlock
            {
                Text = type,
                FontSize = 12,
                Foreground = B("#53389E"),
                Margin = new Thickness(0, 3, 0, 3)
            };
            Grid.SetRow(typeText, rowIndex);
            Grid.SetColumn(typeText, 1);
            specGrid.Children.Add(typeText);
            var noteText = new TextBlock
            {
                Text = note,
                FontSize = 11,
                Foreground = B("#8A90A0"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 3)
            };
            Grid.SetRow(noteText, rowIndex);
            Grid.SetColumn(noteText, 2);
            specGrid.Children.Add(noteText);
            rowIndex++;
        }

        foreach (var spec in FeishuBitable.SpecFields)
        {
            var note = spec.Name switch
            {
                "标题" => "卡片标题，必填",
                "分类1" or "分类2" or "分类3" => "三级分类，列要在、值可空",
                "关键词" => "搜索同义词，一行一个",
                "卡片码" => "主键，必填（速卡生成）",
                "正文" => "直接存 JSON，必填",
                "图片" => "卡片配图，可空",
                "更新时间" => "格式 yyyy/MM/dd HH:mm，关掉「自动填充」",
                "状态" => "单选，选项见手册第四节",
                "本地ID" => "来源标签，可空",
                "作者" => "谁写的/谁改的，可空",
                _ => ""
            };
            SpecRow(spec.Name, spec.TypeLabel, note);
        }
        specBox.Child = specGrid;
        root.Children.Add(specBox);

        scroll.Content = root;

        // ---- 底部按钮 ----
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(18, 8, 18, 16)
        };
        var copy = new Button { Content = "复制诊断信息", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(report.PlainText()); } catch { /* 剪贴板被占用就忽略 */ }
            copy.Content = "已复制";
        };
        var open = new Button { Content = "打开表格", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) =>
        {
            var host = string.IsNullOrWhiteSpace(settings.FeishuTenant) ? "feishu.cn" : settings.FeishuTenant;
            if (settings.FeishuBitableAppToken.Trim().Length == 0) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                $"https://{host}/base/{settings.FeishuBitableAppToken.Trim()}") { UseShellExecute = true });
        };
        var close = new Button
        {
            Content = "关闭",
            Width = 88,
            Padding = new Thickness(0, 6, 0, 6),
            Background = B("#7C4DFF"),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsDefault = true
        };
        close.Click += (_, _) => win.Close();
        buttons.Children.Add(copy);
        buttons.Children.Add(open);
        buttons.Children.Add(close);

        var layout = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(scroll);
        win.Content = layout;

        win.Loaded += (_, _) =>
        {
            if (!Demo) return;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            var scrolled = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                // 文件名带 list 的那次，先把滚动条拉到底，专门拍「标准列清单」那一段
                if (!scrolled && DemoFile.Contains("list", StringComparison.OrdinalIgnoreCase))
                {
                    scrolled = true;
                    scroll.ScrollToEnd();
                    timer.Interval = TimeSpan.FromMilliseconds(600);
                    timer.Start();
                    return;
                }
                try
                {
                    var w = (int)win.ActualWidth;
                    var h = (int)win.ActualHeight;
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(win);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = System.IO.File.Create(System.IO.Path.Combine(
                        System.IO.Directory.GetCurrentDirectory(), DemoFile));
                    enc.Save(fs);
                }
                catch { /* 截图失败不影响自测结论 */ }
                win.Close();
            };
            timer.Start();
        };

        win.ShowDialog();
    }

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = B("#8A90A0"),
        Margin = new Thickness(0, 16, 0, 8)
    };

    private static TextBlock Line(string text, string color) => new()
    {
        Text = text,
        FontSize = 11.5,
        Foreground = B(color),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 3, 0, 0)
    };
}
