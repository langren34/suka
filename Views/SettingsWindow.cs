using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;

namespace ChatSnippet.Views;

/// <summary>
/// 设置窗口：参考 vPaste 的「左侧分组导航 + 右侧分组卡片」布局。
/// 新设置页只需在 _pageNames 加一项，并在 GetPage 中增加对应 BuildXxxPage。
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly MainWindow _host;
    // v1.2.20：按模块拆页——剪贴板、搜索与识别各自独立，连接器改卡片式，数据只留本地存储与备份
    private readonly string[] _pageNames = { "通用", "剪贴板", "搜索与识别", "快捷键", "连接器", "数据", "关于" };
    private readonly string[] _pageIcons = { "⚙", "✂", "⌕", "⌨", "⛓", "▤", "ⓘ" };
    private const int PageGeneral = 0, PageClipboard = 1, PageSearch = 2, PageHotkey = 3, PageConnector = 4, PageData = 5, PageAbout = 6;
    private readonly List<Button> _navButtons = new();
    private readonly Dictionary<int, UIElement> _pageCache = new();
    private readonly TextBlock _pageTitle;
    private readonly ContentControl _pageHost;
    private readonly ScrollViewer _scroll;

    /// <summary>连接器页「多维表格同步」卡片，截图/滚动定位用</summary>
    private Border? syncCardRef;
    private Border? cookieCard;

    /// <summary>连接器页「自建应用凭证」两个输入框：扫码换令牌时优先用这里当前填的值，不必先点保存</summary>

    // 快捷键页控件（切换到该页时创建）
    private uint _mods, _key;
    private TextBox _keyBox = null!;
    private TextBlock _hint = null!;

    private static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet");

    public SettingsWindow(AppSettings settings, MainWindow host)
    {
        _settings = settings;
        _host = host;
        _mods = settings.HotkeyModifiers;
        _key = settings.HotkeyKey;

        Title = $"设置 - {App.DisplayName}";
        Width = 900;
        Height = 640;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = Brush("#F6F7FA");
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(205) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左侧导航
        var side = new Border { Background = Brush("#F0F1F5") };
        var sidePanel = new StackPanel();
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 24, 12, 24) };
        var logo = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
            Child = new TextBlock
            {
                Text = "速", Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        logo.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        brand.Children.Add(logo);
        brand.Children.Add(new TextBlock
        {
            Text = "设置", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brush("#252936"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
        });
        sidePanel.Children.Add(brand);

        for (var i = 0; i < _pageNames.Length; i++)
        {
            var index = i;
            var btn = NavButton($"{_pageIcons[i]}   {_pageNames[i]}");
            btn.Click += (_, _) => SelectPage(index);
            _navButtons.Add(btn);
            sidePanel.Children.Add(btn);
        }
        side.Child = sidePanel;
        root.Children.Add(side);

        // 右侧页面标题 + 可滚动内容
        var right = new Grid { Margin = new Thickness(0) };
        right.SetValue(Grid.ColumnProperty, 1);
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _pageTitle = new TextBlock
        {
            FontSize = 26, FontWeight = FontWeights.Bold, Foreground = Brush("#252936"),
            Margin = new Thickness(30, 24, 24, 18)
        };
        right.Children.Add(_pageTitle);
        _pageHost = new ContentControl();
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _pageHost };
        _scroll.SetValue(Grid.RowProperty, 1);
        right.Children.Add(_scroll);
        root.Children.Add(right);

        Content = root;
        SelectPage(0);
    }

    // ---------- 页面框架 ----------

    private int _selectedPage;

    /// <summary>按编号构建页面（新增页只需在这里加一行）</summary>
    private UIElement BuildPage(int index) => index switch
    {
        PageGeneral => BuildGeneralPage(),
        PageClipboard => BuildClipboardPage(),
        PageSearch => BuildSearchPage(),
        PageHotkey => BuildHotkeyPage(),
        PageConnector => BuildConnectorPage(),
        PageData => BuildDataPage(),
        _ => BuildAboutPage()
    };

    /// <summary>重建某一页（数据变化后刷新状态）；正在看这一页时立即换掉内容</summary>
    private void RefreshPage(int index)
    {
        var page = BuildPage(index);
        _pageCache[index] = page;
        if (_selectedPage == index) _pageHost.Content = page;
    }

    private void SelectPage(int index)
    {
        _pageTitle.Text = _pageNames[index];
        _selectedPage = index;
        if (!_pageCache.TryGetValue(index, out var page))
        {
            page = BuildPage(index);
            _pageCache[index] = page;
        }
        _pageHost.Content = page;
        ApplyNavStyles(index);
    }

    /// <summary>导航选中态：底色/字色/字重都取当前主题，切主题后要重刷一遍</summary>
    private void ApplyNavStyles(int index)
    {
        for (var i = 0; i < _navButtons.Count; i++)
        {
            var active = i == index;
            _navButtons[i].Background = active ? Brush(Theme.Active.Soft) : Brushes.Transparent;
            _navButtons[i].Foreground = active ? Brush(Theme.Active.Ink) : Brush("#444A59");
            _navButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private UIElement BuildGeneralPage()
    {
        var page = PagePanel();
        page.Children.Add(Section("启动与常驻"));
        var autoStart = MakeSwitch(AutoStartService.IsEnabled);
        var autoStartHint = new TextBlock
        {
            Text = AutoStartHintText(),
            FontSize = 11,
            Foreground = Brush("#818797"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, 14)
        };
        autoStart.Click += (_, _) =>
        {
            var wanted = autoStart.IsChecked == true;
            if (AutoStartService.SetEnabled(wanted, out var error))
            {
                App.Log(wanted ? "开机自启已开启" : "开机自启已关闭");
                autoStartHint.Text = wanted
                    ? $"已开启：登录 Windows 后自动在托盘运行（{AutoStartService.ExecutablePath}）"
                    : "已关闭：登录 Windows 后不会自动启动。";
                autoStartHint.Foreground = wanted ? Brush("#43896A") : Brush("#818797");
            }
            else
            {
                autoStart.IsChecked = !wanted;
                App.Log("开机自启设置失败：" + error);
                MessageBox.Show(this, "写入启动项失败：\n" + error, "无法设置开机自启",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
        page.Children.Add(Card(
            Row("开机自动启动", "登录 Windows 后在托盘静默运行，不弹搜索面板；按 Alt+S 或双击悬浮球呼出", autoStart)));
        page.Children.Add(autoStartHint);

        page.Children.Add(Section("面板行为"));
        Border? collapseBadge = null;
        var balloonSwitch = MakeSwitch(_settings.ShowBalloon);
        var balloonHint = new TextBlock
        {
            Text = BalloonHintText(_settings.ShowBalloon),
            FontSize = 11,
            Foreground = Brush("#818797"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, 14)
        };
        balloonSwitch.Click += (_, _) =>
        {
            var wanted = balloonSwitch.IsChecked == true;
            _settings.ShowBalloon = wanted;
            _settings.Save();
            _host.ApplyBalloonSetting(wanted);
            balloonHint.Text = BalloonHintText(wanted);
            balloonHint.Foreground = wanted ? Brush("#43896A") : Brush("#818797");
            if (collapseBadge?.Child is TextBlock badgeText) badgeText.Text = wanted ? "已启用" : "悬浮球已关闭";
            App.Log(wanted ? "已开启悬浮球" : "已关闭悬浮球");
        };
        collapseBadge = Badge(_settings.ShowBalloon ? "已启用" : "悬浮球已关闭");
        var readSwitch = MakeSwitch(_settings.ReadMode);
        var readHint = new TextBlock
        {
            Text = ReadModeHintText(_settings.ReadMode),
            FontSize = 11,
            Foreground = Brush("#818797"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, 14)
        };
        readSwitch.Click += (_, _) =>
        {
            var wanted = readSwitch.IsChecked == true;
            _settings.ReadMode = wanted;
            _settings.Save();
            _host.ApplyReadMode(wanted);
            readHint.Text = ReadModeHintText(wanted);
            readHint.Foreground = wanted ? Brush("#43896A") : Brush("#818797");
            App.Log(wanted ? "已开启阅读模式" : "已关闭阅读模式");
        };
        page.Children.Add(Card(
            Row("显示悬浮球", "桌面边缘的「速」小圆球，颜色跟随强调色主题；双击呼出、按住可拖", balloonSwitch),
            Row("未锁定使用后", "自动收缩成可拖动的悬浮球，双击重新打开", collapseBadge),
            Row("阅读模式", "双击改为打开只读阅览框看全文，复制用卡片下方按钮", readSwitch),
            Row("悬停滚动预览", "鼠标停在卡片上缓慢滚动，查看完整文字与图片", Badge("已启用"))));
        page.Children.Add(balloonHint);
        AddAppearanceSection(page);
        return page;
    }

    // ---------- 外观：强调色主题（v1.2.5） ----------

    private readonly Dictionary<string, Button> _themeButtons = new();

    /// <summary>通用页「外观」分组：速卡紫 / Windows 11 蓝，切换立即全局生效</summary>
    private void AddAppearanceSection(Panel page)
    {
        page.Children.Add(Section("外观"));
        _themeButtons.Clear();

        var options = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var scheme in Theme.All)
        {
            var dot = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Brush(scheme.Accent),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var line = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(new TextBlock { Text = scheme.Label, FontSize = 12.5, Foreground = Brush("#1B1B1B") });

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(dot);
            content.Children.Add(line);

            var btn = new Button
            {
                Content = content,
                Tag = scheme.Id,
                Cursor = Cursors.Hand,
                Padding = new Thickness(10, 8, 12, 8),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            btn.Template = ButtonTemplate(6);
            var id = scheme.Id;
            btn.Click += (_, _) => PickAccent(id);
            _themeButtons[id] = btn;
            options.Children.Add(btn);
        }
        RestyleThemeButtons();

        var hint = new TextBlock
        {
            Text = "速卡紫＝程序原有品牌色；Windows 11 蓝＝跟着系统控件走，最像原生应用。只换强调色（按钮、选中线、图标、标签下划线、悬浮球），"
                 + "卡片与文字仍是 Win11 中性配色；点一下立即生效，不用重启。",
            FontSize = 11,
            Foreground = Brush("#818797"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, 14)
        };

        page.Children.Add(Card(Row("强调色主题", "面板、右键菜单、设置和桌面悬浮球都跟这个颜色", options)));
        page.Children.Add(hint);
    }

    private void RestyleThemeButtons()
    {
        var current = Theme.Normalize(_settings.AccentTheme);
        foreach (var (id, btn) in _themeButtons)
        {
            var on = current == id;
            var scheme = Theme.ById(id);
            btn.Background = on ? Brush(scheme.Soft) : Brushes.White;
            btn.BorderBrush = Brush(on ? scheme.Accent : "#DFE1E6");
            btn.BorderThickness = new Thickness(on ? 2 : 1);
            if (btn.Content is StackPanel sp && sp.Children.OfType<StackPanel>().FirstOrDefault() is { } label
                && label.Children.OfType<TextBlock>().FirstOrDefault() is { } text)
                text.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void PickAccent(string id)
    {
        _settings.AccentTheme = Theme.Normalize(id);
        _settings.Save();
        Theme.Apply(_settings.AccentTheme);
        RestyleThemeButtons();
        // 开关轨道、按钮底色都是建页时取的主题色，切完重建当前页（走缓存外的重建，代价很小）
        ApplyNavStyles(_selectedPage);
        RefreshPage(_selectedPage);
        App.Log("强调色主题：" + Theme.Active.Label);
        // 面板里有些颜色是代码里设的（标签页下划线、锁定按钮），通知它自己刷新一遍
        if (Application.Current.MainWindow is MainWindow mw) mw.Panel?.ApplyTheme();
    }

    /// <summary>剪贴板页（v1.2.20 从「通用」拆出）：记录开关、上限与忽略名单、状态与清理。</summary>
    private UIElement BuildClipboardPage()
    {
        var page = PagePanel();
        page.Children.Add(Section("记录"));

        var clipSwitch = MakeSwitch(_settings.ClipEnabled);
        var clipHint = new TextBlock
        {
            Text = ClipHintText(),
            FontSize = 11,
            Foreground = Brush(_settings.ClipEnabled ? "#43896A" : "#818797"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, 14)
        };
        clipSwitch.Click += (_, _) =>
        {
            var wanted = clipSwitch.IsChecked == true;
            _settings.ClipEnabled = wanted;
            _settings.Save();
            try { App.ApplyClipSettings(_settings); }
            catch (Exception ex) { App.Log("应用剪贴板设置失败: " + ex.Message); }
            clipHint.Text = ClipHintText();
            clipHint.Foreground = Brush(wanted ? "#43896A" : "#818797");
            App.Log(wanted ? "已开启剪贴板历史" : "已关闭剪贴板历史");
        };
        page.Children.Add(Card(
            Row("记录剪贴板历史", "复制过的文字、图片、富文本自动留档，在面板「剪切板」里找回；与卡片数据完全分开", clipSwitch)));
        page.Children.Add(clipHint);

        // ---- 上限：条数 / 图片张数 / 占用 MB ----
        var boxItems = NumBox(_settings.ClipMaxItems);
        var boxImages = NumBox(_settings.ClipMaxImages);
        var boxMB = NumBox(_settings.ClipMaxMB);
        var limitPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        limitPanel.Children.Add(NumLabel("条"));
        limitPanel.Children.Add(boxItems);
        limitPanel.Children.Add(NumLabel("图"));
        limitPanel.Children.Add(boxImages);
        limitPanel.Children.Add(NumLabel("MB"));
        limitPanel.Children.Add(boxMB);
        limitPanel.Children.Add(OutlineButton("保存", () =>
        {
            _settings.ClipMaxItems = ClampInt(boxItems, 300, 20, 2000);
            _settings.ClipMaxImages = ClampInt(boxImages, 50, 0, 2000);
            _settings.ClipMaxMB = ClampInt(boxMB, 50, 5, 4096);
            _settings.Save();
            try { App.ApplyClipSettings(_settings); }
            catch (Exception ex) { App.Log("应用剪贴板上限失败: " + ex.Message); }
            App.Log($"剪贴板上限：{_settings.ClipMaxItems} 条 / {_settings.ClipMaxImages} 张 / {_settings.ClipMaxMB} MB");
            RefreshPage(PageClipboard);
        }));

        // ---- 忽略的应用 ----
        var ignoreBox = new TextBox
        {
            Text = _settings.ClipIgnoreApps,
            Width = 190,
            FontSize = 12,
            Padding = new Thickness(7, 4, 7, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "进程名，逗号分隔，例如 keepass.exe, 1password.exe"
        };
        var ignorePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        ignoreBox.Margin = new Thickness(0, 0, 6, 0);
        ignorePanel.Children.Add(ignoreBox);
        ignorePanel.Children.Add(OutlineButton("选择进程…", () =>
        {
            var picked = IgnoreAppsWindow.Show(this, ignoreBox.Text);
            if (picked == null) return;
            ignoreBox.Text = picked;
            _settings.ClipIgnoreApps = picked;
            _settings.Save();
            try { App.ApplyClipSettings(_settings); }
            catch (Exception ex) { App.Log("应用忽略名单失败: " + ex.Message); }
            App.Log("忽略名单（进程选择器）：" + (picked.Length == 0 ? "（空）" : picked));
        }));
        ignorePanel.Children.Add(OutlineButton("保存", () =>
        {
            _settings.ClipIgnoreApps = ignoreBox.Text.Trim();
            _settings.Save();
            try { App.ApplyClipSettings(_settings); }
            catch (Exception ex) { App.Log("应用忽略名单失败: " + ex.Message); }
            App.Log("忽略名单：" + (_settings.ClipIgnoreApps.Length == 0 ? "（空）" : _settings.ClipIgnoreApps));
        }));

        // ---- 暂停 / 恢复 ----
        var paused = ClipWatcher.Paused;
        var pauseBtn = OutlineButton(paused ? "恢复记录" : "暂停 10 分钟", () =>
        {
            if (ClipWatcher.Paused) ClipWatcher.Resume();
            else ClipWatcher.Pause(TimeSpan.FromMinutes(10));
            RefreshPage(PageClipboard);
        });

        // ---- 清空 ----
        var clearBtn = OutlineButton("清空历史", () =>
        {
            if (App.Clip == null) return;
            var result = MessageBox.Show(this,
                "清空剪贴板历史？\n\n置顶的记录会保留，其余全部删除，不可恢复。",
                "清空剪贴板历史", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (result != MessageBoxResult.OK) return;
            var removed = App.Clip.Clear(keepPinned: true);
            App.Log($"已清空剪贴板历史 {removed} 条");
            RefreshPage(PageClipboard);
        });

        var (count, images, bytes) = App.Clip?.Stats() ?? (0, 0, 0);
        var usage = count == 0 ? "暂无记录" : $"{count} 条 · 图片 {images} 张 · 占用 {FormatBytes(bytes)}";
        var status = ClipWatcher.Paused
            ? $"已暂停，{Math.Ceiling(ClipWatcher.PauseRemaining.TotalMinutes)} 分钟后自动恢复"
            : "记录中";

        page.Children.Add(Section("上限与忽略"));
        page.Children.Add(Card(
            Row("记录上限", "条 / 图 / MB 三个额度；置顶的记录不占额度，超出后从最旧的开始清理", limitPanel),
            Row("忽略的应用", "点「选择进程…」从正在运行的程序里勾选；也可手动填进程名，逗号分隔", ignorePanel)));

        page.Children.Add(Section("状态与清理"));
        page.Children.Add(Card(
            Row("当前占用", $"{usage}（{status}）", Badge("本地 clipboard.db")),
            Row("暂停记录", paused ? "暂停期间不写历史，到期自动恢复" : "临时复制密码等敏感内容时，先暂停记录", pauseBtn),
            Row("清空历史", "置顶记录保留，其余全部删除", clearBtn)));
        return page;
    }

    /// <summary>搜索与识别页（v1.2.20）：图片文字识别开关、两套识别模型与搜索行为说明。</summary>
    private UIElement BuildSearchPage()
    {
        var page = PagePanel();

        page.Children.Add(Section("图片文字识别"));
        var ocrSwitch = MakeSwitch(_settings.AutoOcr);
        var ocrHint = HintBlock(OcrHintText(_settings.AutoOcr));
        ocrSwitch.Click += (_, _) =>
        {
            var wanted = ocrSwitch.IsChecked == true;
            _settings.AutoOcr = wanted;
            _settings.Save();
            OcrQueue.Enabled = wanted;
            if (wanted) OcrQueue.ScanMissing();
            ocrHint.Text = OcrHintText(wanted);
            ocrHint.Foreground = Brush(wanted ? "#43896A" : "#818797");
            App.Log(wanted ? "已开启图片文字识别" : "已关闭图片文字识别");
        };
        page.Children.Add(Card(
            Row("自动识别图片文字",
                "截图里的单号、错误码、提示语也能被搜索到；识别在本机完成，图片不外传", ocrSwitch)));
        page.Children.Add(ocrHint);

        page.Children.Add(Section("识别模型"));
        page.Children.Add(Card(
            ModelRow(OcrModels.Mobile),
            ModelRow(OcrModels.Server)));
        page.Children.Add(HintBlock(ModelNoteText()));

        page.Children.Add(Section("搜索行为"));
        page.Children.Add(Card(
            Row("分批加载", "每屏先放 12 张卡片，滚到底自动续；结果超过 120 张时只保留可视范围，越用越多也不发卡", Badge("已启用")),
            Row("输入去抖", "停止打字约 0.12 秒后才刷新结果，快速连打和整段删除不顿", Badge("已启用")),
            Row("收藏即时生效", "点星标只更新这一张，不重读整个卡片库", Badge("已启用"))));
        page.Children.Add(HintBlock("这些是性能相关行为，按测得的默认值固定，不做开关：卡片量到几千张时仍然稳定。"));
        return page;
    }

    private string ClipHintText() => _settings.ClipEnabled
        ? $"已开启：复制内容自动存入 {App.Clip?.DbPath ?? "clipboard.db"}，只在面板「剪切板」里可见"
        : "已关闭：不再记录新的复制内容，已有历史仍可查看与清理。";

    private static TextBlock NumLabel(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = Brush("#818797"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 5, 0)
    };

    private static TextBox NumBox(int value) => new()
    {
        Text = value.ToString(),
        Width = 54,
        FontSize = 12,
        Padding = new Thickness(6, 3, 6, 3),
        TextAlignment = TextAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0)
    };

    private static int ClampInt(TextBox box, int fallback, int min, int max)
    {
        if (!int.TryParse(box.Text.Trim(), out var v)) v = fallback;
        v = Math.Clamp(v, min, max);
        box.Text = v.ToString();
        return v;
    }

    private static string FormatBytes(long bytes) => bytes >= 1048576
        ? $"{bytes / 1048576.0:F1} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:F0} KB" : $"{bytes} B";

    /// <summary>一套模型的选择行：使用中 / 可切换 / 待下载三种状态</summary>
    private Border ModelRow(OcrModels.Profile profile)
    {
        var ready = OcrModels.IsReady(profile);
        var active = OcrModels.Active.Id == profile.Id;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (active && ready)
        {
            actions.Children.Add(Badge("使用中"));
            var del = OutlineButton("删除", () => DeleteProfile(profile));
            del.Margin = new Thickness(10, 0, 0, 0);
            actions.Children.Add(del);
        }
        else if (ready)
        {
            actions.Children.Add(OutlineButton("切换到此模型", () => ActivateProfile(profile)));
            var del = OutlineButton("删除", () => DeleteProfile(profile));
            del.Margin = new Thickness(10, 0, 0, 0);
            actions.Children.Add(del);
        }
        else
        {
            Button download = null!;
            download = OutlineButton($"下载并使用（{profile.SizeText}）", () => _ = DownloadProfileAsync(profile, download));
            actions.Children.Add(download);
        }

        var title = active ? profile.Title + "（当前）" : profile.Title;
        var desc = $"{profile.Engine} · {profile.Note}";
        if (active && !ready) desc = $"{profile.Engine} · 模型还没下载，点右边按钮下载后再识别";

        return Row(title, desc, actions);
    }

    private static string ModelNoteText()
    {
        var active = OcrModels.Active;
        var ready = OcrModels.IsReady(active);
        var head = ready
            ? $"当前使用：{active.Title}（{active.Engine} · {active.SizeText}），文件在 {active.Dir}。"
            : $"当前选择：{active.Title}，但模型还没下载，图片文字搜索暂不可用。";

        return head + "\n\n怎么选：日常聊天截图、单据、报错提示，用标准模型就够，体积小、单张 0.6 秒、几乎不占内存；" +
               "只有正文很密、字号很小的长截图（表格、代码、缩到 10px 以下的说明）才考虑高精度模型，" +
               "代价是 164.8 MB 磁盘、单张 3.5 秒、识别时内存多占约 200 MB、峰值可达 1.4 GB，8 GB 内存的机器不建议开。\n" +
               "两套模型都在本机运行、图片不外传；切换模型后会自动重扫一遍图片里的文字（不动卡片正文与更新时间），旧模型可在上面直接删掉。";
    }

    private void ActivateProfile(OcrModels.Profile profile)
    {
        OcrModels.SetActive(profile);
        _settings.OcrModel = profile.Id;
        _settings.Save();
        OcrService.ResetEngine();
        App.Log($"识别模型切换为 {profile.Title}（{profile.Engine}）");

        if (_settings.AutoOcr && OcrModels.IsReady(profile))
        {
            OcrQueue.Enabled = true;
            OcrQueue.ScanMissing();
        }
        RefreshPage(PageSearch);
    }

    private void DeleteProfile(OcrModels.Profile profile)
    {
        var isActive = OcrModels.Active.Id == profile.Id;
        var tip = isActive
            ? $"{profile.Title}正在使用，删除后图片文字搜索会停用，直到重新下载。已经识别出来的文字仍保留在卡片里。\n\n确定删除？"
            : $"删除{profile.Title}的模型文件（{profile.SizeText}）？需要时可以再下载。";
        if (MessageBox.Show(this, tip, "删除识别模型", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var (ok, message) = OcrModels.Remove(profile);
        App.Log("删除识别模型：" + message);
        if (!ok)
        {
            MessageBox.Show(this, "删除失败：" + message, "无法删除", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (isActive) OcrService.ResetEngine();
        RefreshPage(PageSearch);
    }

    private async Task DownloadProfileAsync(OcrModels.Profile profile, Button button)
    {
        button.IsEnabled = false;
        button.Content = "下载中…";

        var progress = new Progress<OcrModels.Progress>(p =>
        {
            button.Content = $"{p.Percent}%（{p.Done / 1048576.0:F0}/{p.Total / 1048576.0:F0} MB）";
        });

        try
        {
            var (ok, message) = await OcrModels.DownloadAsync(profile, progress, CancellationToken.None);
            if (ok)
            {
                App.Log("识别模型下载完成：" + message);
                OcrModels.SetActive(profile);
                _settings.OcrModel = profile.Id;
                _settings.Save();
                OcrService.ResetEngine();
                if (_settings.AutoOcr)
                {
                    OcrQueue.Enabled = true;
                    OcrQueue.ScanMissing();
                }
            }
            else
            {
                App.Log("识别模型下载失败：" + message);
                MessageBox.Show(this, "下载失败：\n" + message + "\n\n可以重试，或换个网络环境（主源 ModelScope，备源 HuggingFace）。",
                    "下载失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            App.Log("识别模型下载异常：" + ex);
            MessageBox.Show(this, "下载异常：" + ex.Message, "下载失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RefreshPage(PageSearch);
        }
    }

    /// <summary>启动项状态说明：未开启 / 已开启 / 已开启但指向旧路径</summary>
    private static string AutoStartHintText()
    {
        if (!AutoStartService.IsEnabled) return "当前未开启。开启后会在注册表 HKCU\\…\\Run 写入一项启动命令，关闭即删除。";
        return AutoStartService.PointsToCurrent
            ? $"当前已开启，启动项指向本程序：{AutoStartService.ExecutablePath}"
            : $"启动项指向的不是当前这个程序（可能是移动过 exe 位置）。关掉再开启一次即可修复，当前记录：{AutoStartService.CurrentCommand()}";
    }

    /// <summary>图片文字识别状态说明</summary>
    private static string OcrHintText(bool enabled)
    {
        if (!OcrModels.ActiveReady)
            return "模型还没下载：在上面「识别模型」里选一套下载后即可识别图片里的文字（标准模型 20.5 MB，只在第一次需要）。";
        if (!enabled) return "当前已关闭：图片只按尺寸与标题参与展示，不识别图片里的文字。";
        return OcrService.Ready
            ? $"当前已开启，使用 {OcrService.EngineLabel}；新加或改动的图片会在后台排队识别，不影响打字。"
            : $"开关已打开，但模型加载失败（{OcrService.LastError}）。可在上面重新下载模型后重启本程序。";
    }
    private static string BalloonHintText(bool enabled) => enabled
        ? "已开启：面板关闭后桌面右侧会出现「速」小球，双击呼出（热键与托盘图标照常可用）。"
        : "已关闭：不再显示悬浮球；按热键或右键托盘图标里的「打开搜索面板」呼出。";

    private static string ReadModeHintText(bool enabled) => enabled
        ? "已开启：双击卡片或剪切板记录会打开只读阅览框看全文，复制、粘贴、编辑都在阅览框底部；列表里的复制按钮照常可用。"
        : "已关闭：双击卡片直接复制、双击剪切板记录直接粘贴；想看全文可以右键或在设置里打开阅读模式。";

    /// <summary>分组下的说明文字（灰底小字，成功状态用绿字）</summary>
    private static TextBlock HintBlock(string text, bool ok = false) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = Brush(ok ? "#43896A" : "#818797"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, -8, 4, 14)
    };

    private UIElement BuildDataPage()
    {
        var size = FileSize(Path.Combine(DataDir, "cards.db"));
        var clipSize = FileSize(Path.Combine(DataDir, "clipboard.db"));
        var page = PagePanel();
        page.Children.Add(Section("本地数据"));
        page.Children.Add(Card(
            Row("数据目录", DataDir, OutlineButton("打开目录", () => OpenFolder(DataDir))),
            Row("卡片数据库", $"cards.db · {size}，包含文字、分类、内嵌图片与收藏状态", Badge("本地 SQLite")),
            Row("剪贴板数据库", $"clipboard.db · {clipSize}，与卡片库分开存放、分开清理", Badge("已分库")),
            Row("应用设置", "settings.json · 快捷键、记录上限、强调色、连接器凭证", Badge("自动保存"))));
        page.Children.Add(Section("备份与迁移"));
        Button importButton = null!;
        importButton = OutlineButton("选择 Excel", () => _ = ImportExcelAsync(importButton));
        importButton.Margin = new Thickness(10, 0, 0, 0);
        var importActions = new StackPanel { Orientation = Orientation.Horizontal };
        importActions.Children.Add(OutlineButton("下载模板", DownloadExcelTemplate));
        importActions.Children.Add(importButton);
        page.Children.Add(Card(
            Row("Excel 批量导入", "下载标准模板，按说明填写后导入；支持 text / hyperlink / img JSON；遇错行整批回滚", importActions),
            Row("完整数据导出", "JSON + 图片 ZIP 备份与迁移格式已预留", Badge("后续扩展"))));
        page.Children.Add(HintBlock("日常备份直接整目录复制，或至少保留 cards.db、clipboard.db 与 settings.json；只备份源码目录不含数据。飞书私链图片的登录态放在「连接器 → 飞书」里。"));
        return page;
    }

    private static string FileSize(string path) => File.Exists(path)
        ? $"{new FileInfo(path).Length / 1024.0 / 1024.0:F2} MB"
        : "尚未创建";

    /// <summary>飞书私链图片的 Cookie 认证卡（v1.2.14 起，v1.2.20 挪到连接器页的飞书卡片里）</summary>

    private Border BuildCookieCard()
    {
        var cookieBox = new TextBox
        {
            Text = _settings.FeishuCookiePlain,
            Height = 40,
            FontSize = 12,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.White,
            BorderBrush = Brush("#DDD9EC"),
            BorderThickness = new Thickness(1),
            ToolTip = "形如 name=value; name=value 的一长串；可整段粘贴，程序会去掉「Cookie:」前缀"
        };
        var cookieHint = new TextBlock
        {
            Text = !_settings.HasFeishuCookie
                ? "未配置：飞书私链图片会下载失败，导入时用原链接占位。"
                : "已配置：导入时会携带该凭证下载飞书私链图片。",
            FontSize = 11,
            Foreground = Brush("#818797"),
            TextWrapping = TextWrapping.Wrap
        };
        var cookieActions = new StackPanel { Orientation = Orientation.Horizontal };
        var scanCookie = PrimaryButton("扫码获取 Cookie", () =>
        {
            WebLoginWindow.LastCookieHeader = null;
            WebLoginWindow.LastError = null;
            WebLoginWindow.DemoMode = false;
            var win = new WebLoginWindow(ResolveTenant()) { Owner = this };
            cookieHint.Text = "已打开飞书登录页：扫码登录后点「保存登录态」，这里会自动填上。";
            var ok = win.ShowDialog() == true;
            var header = (WebLoginWindow.LastCookieHeader ?? "").Trim();
            if (ok && header.Length > 0)
            {
                // 没看到会话类 cookie：多半是还没登录完，先问一句，避免把未登录的空壳 Cookie 当成功
                if (header.IndexOf("session", StringComparison.OrdinalIgnoreCase) < 0
                    && MessageBox.Show(this, "这份 Cookie 里没看到会话标记，可能还没登录完成。仍然保存吗？", "确认保存 Cookie",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    cookieHint.Text = "已取消保存，Cookie 未改动。";
                    return;
                }
                var plain = ExcelImportService.NormalizeCookie(header);
                cookieBox.Text = plain;
                _settings.SetFeishuCookie(plain);
                _settings.Save();
                cookieHint.Text = $"已从网页登录态自动填入并保存（{plain.Length} 字符，本机 DPAPI 加密）。";
            }
            else
            {
                var err = WebLoginWindow.LastError ?? "";
                cookieHint.Text = err.Length > 0 ? "扫码取 Cookie 失败：" + err : "已取消，Cookie 未改动。";
            }
        });
        cookieActions.Children.Add(scanCookie);
        var cookieSave = OutlineButton("保存粘贴的 Cookie", () =>
        {
            var plain = ExcelImportService.NormalizeCookie(cookieBox.Text);
            _settings.SetFeishuCookie(plain);
            cookieBox.Text = plain;
            _settings.Save();
            cookieHint.Text = string.IsNullOrWhiteSpace(plain)
                ? "已清除凭证，导入时不再携带 Cookie。"
                : "已保存（本机 DPAPI 加密），仅对 feishu.cn / larksuite.com / larkoffice.com 域请求生效。";
        });
        cookieSave.Margin = new Thickness(10, 0, 0, 0);
        cookieActions.Children.Add(cookieSave);
        var cookieClear = OutlineButton("清除", () =>
        {
            cookieBox.Text = "";
            _settings.FeishuCookie = "";
            _settings.Save();
            cookieHint.Text = "已清除凭证，导入时不再携带 Cookie。";
        });
        cookieClear.Margin = new Thickness(10, 0, 0, 0);
        cookieActions.Children.Add(cookieClear);

        var cookieFlow = new StackPanel();
        cookieFlow.Children.Add(new TextBlock
        {
            Text = "知识库 / 文档里导出的图片是私链：浏览器能打开，程序直接请求会被拒（HTTP 401）。这里存一份网页登录态，专门用来下这类图片。同步卡片走应用身份，和它无关——不同步图片可以完全不管这一块。",
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap
        });
        cookieFlow.Children.Add(new TextBlock
        {
            Text = "Cookie（点下面的「扫码获取 Cookie」自动填，也可以手工粘贴一整串 name=value）",
            FontSize = 11,
            Foreground = Brush("#5A6072"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 5)
        });
        cookieBox.Margin = new Thickness(0, 0, 0, 0);
        cookieFlow.Children.Add(cookieBox);
        cookieActions.Margin = new Thickness(0, 10, 0, 0);
        cookieFlow.Children.Add(cookieActions);
        cookieHint.Margin = new Thickness(0, 8, 0, 0);
        cookieFlow.Children.Add(cookieHint);

        var border = new Border
        {
            Background = Brush("#FAFAFD"),
            CornerRadius = new CornerRadius(10),
            BorderBrush = Brush("#E8E9EF"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(14, 12, 14, 12),
            Child = cookieFlow
        };
        cookieCard = border;
        return border;
    }

    private UIElement BuildHotkeyPage()
    {
        var page = PagePanel();
        page.Children.Add(Section("全局"));

        _keyBox = new TextBox
        {
            Text = AppSettings.Display(_mods, _key),
            Width = 220,
            Height = 42,
            FontSize = 15,
            IsReadOnly = true,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.White,
            BorderBrush = Brush("#DDD9EC"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        _keyBox.KeyDown += OnKeyDown;
        page.Children.Add(Card(
            Row("呼出搜索面板", "点击右侧输入框，直接按下新组合键（需含 Ctrl / Alt / Shift / Win 之一）", _keyBox)));

        _hint = new TextBlock
        {
            Text = "保存后立即生效；若组合键被其他软件占用，会提示并恢复原设置。",
            FontSize = 11, Foreground = Brush("#818797"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -8, 4, _host.HotkeyRegistered ? 14 : 6)
        };
        page.Children.Add(_hint);

        // 启动时热键没抢到（被别的软件占用）：这里明说一句，否则用户只会觉得「按了没反应」
        if (!_host.HotkeyRegistered)
            page.Children.Add(new TextBlock
            {
                Text = $"⚠ 当前 {_settings.HotkeyDisplay()} 已被别的软件占用，面板呼不出来（只能点悬浮球）。" +
                       "换一个组合键，点「保存快捷键」立刻生效。",
                FontSize = 11, Foreground = Brush("#C2410C"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 0, 4, 14)
            });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 22) };
        actions.Children.Add(OutlineButton("恢复默认 Alt+S", () =>
        {
            _mods = 1; _key = 0x53;
            _keyBox.Text = AppSettings.Display(_mods, _key);
            _hint.Text = "已恢复为默认组合键，点击「保存」后生效。";
        }));
        var save = PrimaryButton("保存快捷键", SaveHotkey);
        save.Margin = new Thickness(10, 0, 0, 0);
        actions.Children.Add(save);
        page.Children.Add(actions);

        page.Children.Add(Section("编辑器内"));
        page.Children.Add(Card(
            Row("加粗", null, KeyText("Ctrl + B")),
            Row("斜体", null, KeyText("Ctrl + I")),
            Row("下划线", null, KeyText("Ctrl + U"))));
        page.Children.Add(Section("搜索面板"));
        page.Children.Add(Card(Row("关闭面板", "未锁定时收缩为悬浮球", KeyText("Esc"))));
        return page;
    }

    /// <summary>
    /// 把内置的《速卡 × 飞书多维表格搭建手册》导出到用户选的本地路径。
    /// 手册以嵌入资源打进 exe，单文件程序拷到哪都带着它，不需要旁边再放一份 md。
    /// </summary>
    private void ExportHandbook()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出《速卡 × 飞书多维表格搭建手册》",
            FileName = "飞书多维表格搭建手册.md",
            DefaultExt = ".md",
            Filter = "Markdown 文件 (*.md)|*.md|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var asm = typeof(SettingsWindow).Assembly;
            var res = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("飞书多维表格搭建手册.md", StringComparison.Ordinal));
            if (res == null) throw new InvalidOperationException("程序里没有找到内置的手册资源");
            using (var src = asm.GetManifestResourceStream(res)!)
            using (var dst = File.Create(dlg.FileName))
                src.CopyTo(dst);

            if (MessageBox.Show(this, "手册已导出到：\n" + dlg.FileName + "\n\n现在打开看看？", "导出完成",
                    MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK)
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出失败：" + ex.Message, "导出手册", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>连接器页（v1.2.20 卡片式）：一个平台一张卡，授权方式与凭证都收在卡里；以后接新平台再加一张卡即可。</summary>
    private UIElement BuildConnectorPage()
    {
        var page = PagePanel();

        page.Children.Add(new TextBlock
        {
            Text = "飞书这条线只有两件事，各自独立：① 同步卡片——自建应用走 API，填 App ID / App Secret 即可；② 下载知识库私链图片——额外存一份网页登录态（Cookie）。只做同步的话，② 可以不填。",
            FontSize = 12,
            Foreground = Brush("#6E7485"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 0, 4, 14)
        });
        // ---- 卡片头：图标 / 名称 / 租户与登录状态 / 状态胶囊 ----
        var headGrid = new Grid();
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.Children.Add(new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = Brush("#3370FF"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "飞", Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        });
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        titleStack.SetValue(Grid.ColumnProperty, 1);
        titleStack.Children.Add(new TextBlock
        {
            Text = "飞书", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brush("#23262F")
        });
        // 应用身份就绪：App ID / Secret 与两张表的 app_token、table_id 都填了，同步直接走 API
        var appReady = !string.IsNullOrWhiteSpace(_settings.FeishuAppId)
                       && !string.IsNullOrWhiteSpace(_settings.FeishuAppSecret)
                       && !string.IsNullOrWhiteSpace(_settings.FeishuBitableAppToken)
                       && !string.IsNullOrWhiteSpace(_settings.FeishuBitableTableId);
        var loginKind = appReady ? "应用身份就绪（API 直连）"
            : _settings.HasFeishuAppCredentials ? "已填应用凭证，补上表格位置就能同步"
            : "还没填 App ID / App Secret";
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{ResolveTenant()} · {loginKind}",
            FontSize = 11, Foreground = Brush("#8A90A0"), Margin = new Thickness(0, 4, 0, 0)
        });
        headGrid.Children.Add(titleStack);
        var headBadge = Badge(_settings.FeishuConnected
            ? appReady ? "多维表格已连 · 应用身份" : "应用身份已就绪"
            : "未填应用凭证");
        headBadge.SetValue(Grid.ColumnProperty, 2);
        headGrid.Children.Add(headBadge);

        var appIdBox = new TextBox
        {
            Text = _settings.FeishuAppId,
            Padding = new Thickness(8, 0, 8, 0),
            Height = 38,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.White,
            BorderBrush = Brush("#DDD9EC"),
            BorderThickness = new Thickness(1),
            ToolTip = "开发者后台 → 凭证与基础信息 → App ID（cli_ 开头）"
        };
        var secretBox = new PasswordBox
        {
            Password = SecretBox.Unprotect(_settings.FeishuAppSecret),
            Padding = new Thickness(8, 0, 8, 0),
            Height = 38,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.White,
            BorderBrush = Brush("#DDD9EC"),
            BorderThickness = new Thickness(1),
            ToolTip = "开发者后台 → 凭证与基础信息 → App Secret"
        };

        var formPanel = new StackPanel();
        formPanel.Children.Add(new TextBlock
        {
            Text = "凭证只存在本机（App Secret 用 Windows DPAPI 加密）。暂时不同步表格，这两项可以先留空。",
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0)
        });
        foreach (var (label, box) in new (string, UIElement)[]
                 {
                     ("App ID", appIdBox), ("App Secret", secretBox)
                 })
        {
            formPanel.Children.Add(new TextBlock
            {
                Text = label, FontSize = 12, Foreground = Brush("#5A6072"), Margin = new Thickness(0, 12, 0, 6)
            });
            formPanel.Children.Add(box);
        }
        var notices = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 16) };

        void SaveCreds()
        {
            _settings.FeishuAppId = appIdBox.Text.Trim();
            _settings.FeishuAppSecret = SecretBox.Protect(secretBox.Password.Trim());
            _settings.Save();
        }

        var saveButton = OutlineButton("保存凭证", () =>
        {
            SaveCreds();
            notices.Text = "凭证已保存。";
        });
        actions.Children.Add(saveButton);

        var developer = OutlineButton("打开开发者后台", () =>
            Process.Start(new ProcessStartInfo(FeishuConnector.DeveloperUrl) { UseShellExecute = true }));
        developer.Margin = new Thickness(10, 0, 0, 0);
        actions.Children.Add(developer);

        var credBody = new StackPanel();
        credBody.Children.Add(formPanel);
        credBody.Children.Add(actions);
        credBody.Children.Add(notices);

        var credStack = new StackPanel();
        credStack.Children.Add(new Border { Padding = new Thickness(18, 14, 18, 14), Child = headGrid });
        credStack.Children.Add(new Border { Height = 1, Background = Brush("#EEEFF3") });
        credStack.Children.Add(new Border { Padding = new Thickness(18, 14, 18, 14), Child = credBody });

        var credCard = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            BorderBrush = Brush("#E8E9EF"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
            Child = credStack
        };
        page.Children.Add(Section("① 飞书自建应用（应用身份，走 API）"));
        page.Children.Add(credCard);

        // ---- ② 多维表格同步：表格当共享卡片库，两表分流 ----
        page.Children.Add(Section("② 多维表格同步（多人共用一份卡片库）"));

        TextBox MakeSyncBox(string text, string tip) => new()
        {
            Text = text,
            Padding = new Thickness(8, 0, 8, 0),
            Height = 36,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.White,
            BorderBrush = Brush("#DDD9EC"),
            BorderThickness = new Thickness(1),
            ToolTip = tip
        };

        var syncLinkBox = MakeSyncBox("", "粘贴正式表分享链接，会自动拆出 app_token 与 table_id");
        var syncAppBox = MakeSyncBox(_settings.FeishuBitableAppToken, "base 链接里 /base/ 后面那一段");
        var syncTableBox = MakeSyncBox(_settings.FeishuBitableTableId, "正式表 table_id：链接 ?table= 后面那一段");
        var syncPendingLinkBox = MakeSyncBox("", "粘贴待校验表分享链接，会自动拆出 table_id");
        var syncPendingBox = MakeSyncBox(_settings.FeishuBitablePendingTableId, "待校验表 table_id：软件上传的卡片先进这张表");
        var syncInterval = new ComboBox
        {
            Width = 96,
            Height = 34,
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = new[] { "1 分钟", "5 分钟", "10 分钟", "30 分钟", "60 分钟" },
            SelectedIndex = Math.Max(0, Array.IndexOf(new[] { 1, 5, 10, 30, 60 }, _settings.FeishuSyncMinutes))
        };
        var syncAuto = new CheckBox
        {
            Content = "开启定时同步",
            FontSize = 12,
            Foreground = Brush("#303542"),
            IsChecked = _settings.FeishuSyncEnabled,
            VerticalAlignment = VerticalAlignment.Center
        };

        var syncStatus = new TextBlock
        {
            Text = SyncStatusText(),
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };

        var syncGrid = new StackPanel();

        // 顶部只留一句摘要 + 「使用说明」按钮：细节全在手册里，界面不再堆大段灰字
        TextBlock GroupLabel(string text) => new()
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("#303542"),
            Margin = new Thickness(0, 16, 0, 2)
        };

        var handbookBtn = OutlineButton("使用说明", ExportHandbook);
        handbookBtn.HorizontalAlignment = HorizontalAlignment.Right;
        handbookBtn.VerticalAlignment = VerticalAlignment.Center;

        var syncSummary = new TextBlock
        {
            Text = _settings.FeishuSingleTable
                ? "飞书表格当共享卡片库：单表模式下速卡直接读写正式表，新建与改动立即落到表里，没有人工复核这一步。"
                : "飞书表格当共享卡片库：正式表人工校验后只读，速卡上传先进待校验表等人工合并。",
            FontSize = 12,
            Foreground = Brush("#5A6072"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        var syncHead = new Grid();
        syncHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        syncHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(syncSummary, 0);
        Grid.SetColumn(handbookBtn, 1);
        syncHead.Children.Add(syncSummary);
        syncHead.Children.Add(handbookBtn);
        syncGrid.Children.Add(syncHead);

        syncGrid.Children.Add(GroupLabel("① 表结构"));
        var modeTwo = new RadioButton
        {
            Content = "两表：正式表 + 待校验表（上传先进待校验表，人工复核后再合并）",
            FontSize = 12,
            Foreground = Brush("#303542"),
            GroupName = "SyncTableMode",
            IsChecked = !_settings.FeishuSingleTable,
            Margin = new Thickness(0, 2, 0, 4)
        };
        var modeSingle = new RadioButton
        {
            Content = "单表：只用正式表（新建与改动直接写入正式表，不做人工复核）",
            FontSize = 12,
            Foreground = Brush("#303542"),
            GroupName = "SyncTableMode",
            IsChecked = _settings.FeishuSingleTable,
            Margin = new Thickness(0, 0, 0, 4)
        };
        syncGrid.Children.Add(modeTwo);
        syncGrid.Children.Add(modeSingle);

        UIElement Field(string label, UIElement box)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Brush("#5A6072"), Margin = new Thickness(0, 10, 0, 5) });
            sp.Children.Add(box);
            return sp;
        }

        syncGrid.Children.Add(GroupLabel("② 表的位置"));
        syncGrid.Children.Add(Field("正式表链接（粘贴自动拆填下面两项）", syncLinkBox));
        syncGrid.Children.Add(Field("app_token", syncAppBox));
        syncGrid.Children.Add(Field("正式表 table_id", syncTableBox));

        var pendingFields = new StackPanel();
        pendingFields.Children.Add(Field("待校验表链接（同一份文档里另一张表）", syncPendingLinkBox));
        pendingFields.Children.Add(Field("待校验表 table_id", syncPendingBox));
        syncGrid.Children.Add(pendingFields);

        syncGrid.Children.Add(GroupLabel("③ 同步方式"));
        var syncRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        syncRow.Children.Add(syncAuto);
        syncRow.Children.Add(new TextBlock { Text = "   间隔", FontSize = 12, Foreground = Brush("#5A6072"), VerticalAlignment = VerticalAlignment.Center });
        syncRow.Children.Add(syncInterval);
        syncGrid.Children.Add(syncRow);

        // ---- 作者签名：新建/编辑卡片时弹窗的默认名字，同步到两张表的「作者」列 ----
        syncGrid.Children.Add(GroupLabel("④ 作者签名"));
        syncGrid.Children.Add(new TextBlock
        {
            Text = "填了名字之后，新建/编辑卡片保存时不再弹签名窗，直接按这里的名字签名（想换就改这里）；留空才弹窗问一次，勾「记住」就写进这里。签过名的卡片同步到飞书「作者」列。",
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6)
        });
        var signatureBox = MakeSyncBox(_settings.AuthorSignature, "例如：示例用户。留空 = 保存时弹窗问一次");
        syncGrid.Children.Add(signatureBox);
        var signatureAtLoad = _settings.AuthorSignature;

        void SaveSyncConfig()
        {
            _settings.FeishuBitableAppToken = syncAppBox.Text.Trim();
            _settings.FeishuBitableTableId = syncTableBox.Text.Trim();
            _settings.FeishuBitablePendingTableId = syncPendingBox.Text.Trim();
            _settings.FeishuTableMode = modeSingle.IsChecked == true ? AppSettings.TableModeSingle : AppSettings.TableModeTwo;
            _settings.FeishuSyncEnabled = syncAuto.IsChecked == true;
            _settings.FeishuSyncMinutes = new[] { 1, 5, 10, 30, 60 }[Math.Max(0, syncInterval.SelectedIndex)];
            // 这一页打开后，签名弹窗可能已经把名字记住了（另一份设置实例写的文件）：
            // 用户没动过输入框就采用磁盘上的最新值，别把记住的签名又清空
            _settings.AuthorSignature = AppSettings.MergeSignature(signatureBox.Text, signatureAtLoad);
            _settings.Save();
            _host.ApplySyncSettings();
        }

        syncLinkBox.TextChanged += (_, _) =>
        {
            var (app, table) = FeishuBitable.ParseLink(syncLinkBox.Text);
            if (app.Length > 0) syncAppBox.Text = app;
            if (table.Length > 0) syncTableBox.Text = table;
        };

        syncPendingLinkBox.TextChanged += (_, _) =>
        {
            var (app, table) = FeishuBitable.ParseLink(syncPendingLinkBox.Text);
            if (app.Length > 0 && syncAppBox.Text.Trim().Length == 0) syncAppBox.Text = app;
            if (table.Length > 0) syncPendingBox.Text = table;
        };

        var syncActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 4) };
        var syncBusy = false;

        async Task RunAsync(bool testOnly)
        {
            if (syncBusy) return;
            SaveSyncConfig();
            if (!_settings.FeishuConnected)
            {
                if (testOnly)
                {
                    var r0 = await FeishuBitable.DiagnoseAsync(_settings);
                    syncStatus.Text = r0.Headline;
                    ConnectionTestDialog.Show(this, r0, _settings);
                    return;
                }
                syncStatus.Text = "还没填飞书自建应用的 App ID / App Secret。填好这两个、再把应用加成多维表格的协作者就能同步——不需要扫码，也不需要回调地址。";
                return;
            }
            if (!_settings.FeishuBitableConfigured)
            {
                if (testOnly)
                {
                    var r1 = await FeishuBitable.DiagnoseAsync(_settings);
                    syncStatus.Text = r1.Headline;
                    ConnectionTestDialog.Show(this, r1, _settings);
                    return;
                }
                syncStatus.Text = "请先粘贴正式表链接（或手填 app_token / 正式表 table_id）。";
                return;
            }
            syncBusy = true;
            syncStatus.Text = testOnly ? "正在测试连接…" : "正在同步…";
            try
            {
                if (testOnly)
                {
                    var report = await FeishuBitable.DiagnoseAsync(_settings);
                    syncStatus.Text = report.Headline + "（详情见弹窗）";
                    ConnectionTestDialog.Show(this, report, _settings);
                    return;
                }
                else if (_settings.FeishuSyncEnabled)
                {
                    // 勾了自动同步：直接全量落地，不弹窗
                    var r = await FeishuBitable.SyncAsync(_settings, _host.Store);
                    syncStatus.Text = r.Summary;
                    if (r.Ok) _host.RefreshCards();
                }
                else
                {
                    // 没勾自动同步：先出预览，勾选哪条才同步哪条
                    syncBusy = false;
                    syncStatus.Text = await _host.PreviewFeishuSyncAsync();
                    syncStatus.Text += "　上次同步：" + DateTime.Now.ToString("MM-dd HH:mm");
                    return;
                }
            }
            finally
            {
                syncBusy = false;
            }
        }

        syncGrid.Children.Add(GroupLabel("⑤ 操作"));
        var testButton = OutlineButton("测试连接", () => _ = RunAsync(true));
        var syncButton = PrimaryButton("立即同步", () => _ = RunAsync(false));
        syncButton.Margin = new Thickness(10, 0, 0, 0);
        syncActions.Children.Add(testButton);
        syncActions.Children.Add(syncButton);
        var uploadAll = OutlineButton("提交全部未上传", () => _ = UploadAllAsync());
        uploadAll.Margin = new Thickness(10, 0, 0, 0);
        syncActions.Children.Add(uploadAll);

        // 表结构切换：单表模式把待校验表两栏收起来，按钮和摘要跟着改口径
        void ApplyModeUi()
        {
            var single = modeSingle.IsChecked == true;
            pendingFields.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
            syncSummary.Text = single
                ? "飞书表格当共享卡片库：单表模式下速卡直接读写正式表，新建与改动立即落到表里，没有人工复核这一步。"
                : "飞书表格当共享卡片库：正式表人工校验后只读，速卡上传先进待校验表等人工合并。";
            uploadAll.Content = single ? "全部写入正式表" : "提交全部未上传";
        }
        modeTwo.Checked += (_, _) => ApplyModeUi();
        modeSingle.Checked += (_, _) => ApplyModeUi();
        ApplyModeUi();

        async Task UploadAllAsync()
        {
            SaveSyncConfig();
            if (!_settings.FeishuConnected) { syncStatus.Text = "还没填 App ID / App Secret：填好后把应用加成表格协作者就能上传，不需要扫码。"; return; }
            if (!_settings.FeishuBitableTwoWayConfigured)
            {
                syncStatus.Text = _settings.FeishuSingleTable ? "先填正式表 table_id，才有地方写入。" : "先填待校验表 table_id，才有地方接收上传。";
                return;
            }
            var waiting = _settings.FeishuSingleTable
                ? _host.Store.Cards.Count(c => !c.SourceId.StartsWith("rec", StringComparison.Ordinal))
                : _host.Store.Cards.Count(c => !c.SourceId.StartsWith("rec", StringComparison.Ordinal)
                                                && string.IsNullOrWhiteSpace(c.PendingRecordId));
            if (waiting == 0)
            {
                syncStatus.Text = _settings.FeishuSingleTable
                    ? "本地没有还没写进正式表的卡片。"
                    : "本地没有待上传的卡片（都在待校验或正式表里了）。";
                return;
            }
            var confirm = _settings.FeishuSingleTable
                ? $"把本地 {Math.Min(waiting, 200)} 张卡片直接写入正式表？\n\n单表模式：每张新建一行、状态「正常」，不经过人工复核。"
                : $"把本地 {Math.Min(waiting, 200)} 张还没交过的卡片提交到待校验表？\n\n只上传，不动正式表；人工校验后再并入正式表。";
            if (MessageBox.Show(this, confirm,
                    _settings.FeishuSingleTable ? "写入正式表" : "批量提交",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            syncStatus.Text = "正在提交…";
            var (pushed, failed, total, error) = await FeishuBitable.UploadAllAsync(_settings, _host.Store);
            var done = _settings.FeishuSingleTable ? $"已写入 {pushed} 张到正式表" : $"已提交 {pushed} 张到待校验表";
            syncStatus.Text = failed == 0
                ? done + (total >= 200 ? "（单轮上限 200，可再点一次继续）" : "")
                : $"提交 {pushed} 张成功，{failed} 张失败：{error}";
            _host.RefreshCards();
        }
        var openTable = OutlineButton("打开表格", () =>
        {
            SaveSyncConfig();
            if (_settings.FeishuBitableAppToken.Length == 0) { syncStatus.Text = "还没有填写 app_token。"; return; }
            var host = string.IsNullOrWhiteSpace(_settings.FeishuTenant) ? "feishu.cn" : _settings.FeishuTenant;
            Process.Start(new ProcessStartInfo($"https://{host}/base/{_settings.FeishuBitableAppToken}") { UseShellExecute = true });
        });
        openTable.Margin = new Thickness(10, 0, 0, 0);
        syncActions.Children.Add(openTable);
        syncGrid.Children.Add(syncActions);
        syncGrid.Children.Add(syncStatus);

        syncGrid.Children.Add(new TextBlock
        {
            Text = "表格怎么建、字段什么含义、应用要开哪些权限，全在「使用说明」那份手册里，可以另存到本地。",
            FontSize = 11,
            Foreground = Brush("#A0A5B4"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        });

        var syncCard = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            BorderBrush = Brush("#E8E9EF"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
            Padding = new Thickness(18, 15, 18, 15),
            Child = syncGrid
        };
        syncCardRef = syncCard;

        page.Children.Add(syncCard);

        // ---- ③ 私链图片：只给网页图片用，和同步无关 ----
        page.Children.Add(Section("③ 飞书图片认证（Cookie，可选）"));
        page.Children.Add(BuildCookieCard());
        page.Children.Add(HintBlock("这块只影响下载知识库私链图片；坏了大不了导入时用原链接占位，同步照常。", false));
        page.Children.Add(Section("接入步骤（照这四步走一遍）"));
        page.Children.Add(Card(
            Row("1. 建自建应用", "开发者后台创建「企业自建应用」，拿到 App ID / App Secret 填到上面", Badge("一次性")),
            Row("2. 开权限（应用身份）", "读记录 base:record:read、读字段 base:field:read、改字段 base:field:update、写记录 base:record:create/update、传图下载 docs:document.media:upload/download", Badge("按需增加")),
            Row("3. 把应用加成表格协作者", "打开多维表格 → 右上「···」→「更多」→「添加文档应用」→ 选应用 → 权限「可编辑」", Badge("必须做")),
            Row("4. 填表的位置", "上面「多维表格同步」里粘正式表链接（两表模式再加待校验表），点「测试连接」", Badge("约 30 秒"))));

        var footer = new TextBlock
        {
            Text = "同步与传图全部用应用身份调接口：不走 OAuth，不需要重定向 URL（回调地址），后台「安全设置」里那一栏可以空着。③ 里的扫码只是登录飞书网页取 Cookie，给私链图片用，和回调地址没有任何关系。",
            FontSize = 11,
            Foreground = Brush("#8A90A0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -6, 4, 14)
        };
        page.Children.Add(footer);

        page.Children.Add(new TextBlock
        {
            Text = "以后新增的微信 / 企业微信 / Notion 等连接器，会以同样的卡片出现在这里。",
            FontSize = 11,
            Foreground = Brush("#A0A5B4"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, -6, 4, 8)
        });
        return page;
    }

    private string SyncStatusText()
    {
        if (!_settings.FeishuBitableConfigured) return "尚未配置多维表格：贴一条表格链接即可。";
        var last = _settings.FeishuLastSyncAt > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(_settings.FeishuLastSyncAt).ToLocalTime().ToString("MM-dd HH:mm")
            : "尚未同步";
        var mode = _settings.FeishuSingleTable
            ? "单表模式，直接读写正式表"
            : _settings.FeishuBitableTwoWayConfigured ? "两表分工已就绪" : "待校验表未填，只能从正式表下拉";
        return $"上次同步：{last}；{mode}；{(_settings.FeishuSyncEnabled ? "定时同步已开启" : "仅手动同步")}";
    }

    private string ResolveTenant()
    {
        if (!string.IsNullOrWhiteSpace(_settings.FeishuTenant)) return _settings.FeishuTenant;
        if (!string.IsNullOrWhiteSpace(ExcelImportService.LastFeishuHost)) return ExcelImportService.LastFeishuHost;
        return "feishu.cn";
    }

    private string AccountLine()
    {
        if (!_settings.FeishuConnected) return "未填应用凭证：把自建应用的 App ID / App Secret 填在这里就能用，不用扫码，也不用回调地址。";
        var table = !_settings.FeishuBitableConfigured
            ? "表格位置还没填全，先去上面「多维表格同步」贴链接"
            : _settings.FeishuSingleTable ? "正式表位置已填（单表模式）" : "两张表的 app_token / table_id 已填";
        return $"应用身份：{_settings.FeishuAppId}；{table}。token 每次由 App ID / Secret 现换，本机不存授权码。";
    }

    private UIElement BuildAboutPage()
    {
        var page = PagePanel();
        var hero = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 26) };
        var heroLogo = new Border
        {
            Width = 68, Height = 68, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "速", Foreground = Brushes.White, FontSize = 36, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        heroLogo.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        hero.Children.Add(heroLogo);
        hero.Children.Add(new TextBlock
        {
            Text = App.DisplayNameFull, FontSize = 22, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4)
        });
        hero.Children.Add(new TextBlock
        {
            Text = $"版本 v{CurrentVersion()} · Windows x64 · 本地运行", FontSize = 12, Foreground = Brush("#818797"),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        page.Children.Add(hero);
        page.Children.Add(Card(
            Row("常用内容，随搜随用", "本地知识卡片、三级分类、富文本与图片，一键复制或自动粘贴到 QQ、飞书。", Badge("WPF / .NET 8"))));
        return page;
    }

    // ---------- Excel 批量导入 ----------

    private void DownloadExcelTemplate()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"保存{App.DisplayName}标准导入模板",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            FileName = "ChatSnippet_Excel导入模板.xlsx",
            AddExtension = true,
            OverwritePrompt = true
        };
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) dialog.InitialDirectory = downloads;
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ExcelTemplateService.Create(dialog.FileName);
            MessageBox.Show(this,
                "标准模板已保存：\n" + dialog.FileName + "\n\n示例图片位于同目录的 ChatSnippet_assets 文件夹，移动模板时请一起移动。\n请先查看「填写说明」，再替换「卡片数据」中的示例行。",
                "模板下载完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            App.Log("Excel 模板生成失败：" + ex);
            MessageBox.Show(this, "模板生成失败：\n" + ex.Message + "\n\n若文件已在 Excel 中打开，请先关闭后重试。",
                "无法保存模板", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ImportExcelAsync(Button button)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择飞书知识库 Excel 模板",
            Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            Multiselect = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        button.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(text => button.Content = text);
            ExcelImportService.FeishuCookie = ExcelImportService.NormalizeCookie(_settings.FeishuCookiePlain);
            var plan = await ExcelImportService.LoadAsync(dialog.FileName, _host.Store, progress);
            if (!string.IsNullOrEmpty(plan.FatalError))
            {
                MessageBox.Show(this, plan.FatalError, "无法导入", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var preview = new ExcelImportPreviewWindow(plan, _host.Store, _host) { Owner = this };
            if (preview.ShowDialog() == true)
            {
                RefreshPage(PageData);
            }
        }
        catch (Exception ex)
        {
            App.Log("Excel 导入预览失败：" + ex);
            MessageBox.Show(this, "导入准备失败：\n" + ex.Message, "无法导入",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            button.Content = "选择 Excel";
            button.IsEnabled = true;
        }
    }

    // ---------- 快捷键保存与录入 ----------

    private void SaveHotkey()
    {
        var oldMods = _settings.HotkeyModifiers;
        var oldKey = _settings.HotkeyKey;
        _settings.HotkeyModifiers = _mods;
        _settings.HotkeyKey = _key;
        if (_host.ApplyHotkey())
        {
            _settings.Save();
            App.Log($"快捷键已修改为 {AppSettings.Display(_mods, _key)}");
            _hint.Text = $"已保存并生效：{AppSettings.Display(_mods, _key)}";
            _hint.Foreground = Brush("#43896A");
        }
        else
        {
            _settings.HotkeyModifiers = oldMods;
            _settings.HotkeyKey = oldKey;
            _host.ApplyHotkey();
            _hint.Text = "该组合键注册失败（可能被其他软件占用），请换一个再保存。";
            _hint.Foreground = Brushes.IndianRed;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None)
        {
            _hint.Text = "需要同时按住 Ctrl / Alt / Shift / Win 之一，再按字母、数字或 F 键。";
            _hint.Foreground = Brushes.IndianRed;
            return;
        }
        _mods = (uint)((mods.HasFlag(ModifierKeys.Alt) ? 1 : 0)
                       | (mods.HasFlag(ModifierKeys.Control) ? 2 : 0)
                       | (mods.HasFlag(ModifierKeys.Shift) ? 4 : 0)
                       | (mods.HasFlag(ModifierKeys.Windows) ? 8 : 0));
        _key = (uint)KeyInterop.VirtualKeyFromKey(key);
        _keyBox.Text = AppSettings.Display(_mods, _key);
        _hint.Text = "已录入，点击「保存快捷键」立即生效。";
        _hint.Foreground = Brush("#818797");
    }

    // ---------- 可复用 UI 组件：后续新设置页直接使用 ----------

    /// <summary>程序版本从程序集读取，避免界面写死版本号与 exe 版本不一致。</summary>
    private static string CurrentVersion()
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var cut = info.IndexOf('+');
            return cut > 0 ? info[..cut] : info;
        }
        var v = asm.GetName().Version;
        return v == null ? "?" : v.ToString(3);
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private static StackPanel PagePanel() => new() { Margin = new Thickness(30, 0, 30, 30) };

    /// <summary>开关控件：42×23 的圆角轨道 + 白色圆点，开启时轨道变紫、圆点右移</summary>
    private static System.Windows.Controls.Primitives.ToggleButton MakeSwitch(bool isOn)
    {
        var toggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            IsChecked = isOn,
            Width = 42,
            Height = 23,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "点击切换"
        };

        var track = new FrameworkElementFactory(typeof(Border), "Track");
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11.5));
        track.SetValue(Border.BackgroundProperty, Brush("#D9DDE9"));

        var thumb = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse), "Thumb");
        thumb.SetValue(FrameworkElement.WidthProperty, 17.0);
        thumb.SetValue(FrameworkElement.HeightProperty, 17.0);
        thumb.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        thumb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        thumb.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 0, 0, 0));
        thumb.SetValue(System.Windows.Shapes.Shape.FillProperty, Brushes.White);
        track.AppendChild(thumb);

        var template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton)) { VisualTree = track };

        var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, Brush(Theme.Active.Accent)) { TargetName = "Track" });
        on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right) { TargetName = "Thumb" });
        on.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 3, 0)) { TargetName = "Thumb" });
        template.Triggers.Add(on);

        toggle.Template = template;
        return toggle;
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text, FontSize = 13, Foreground = Brush("#6E7485"),
        Margin = new Thickness(4, 2, 4, 9)
    };

    private static Border Card(params UIElement[] rows)
    {
        var panel = new StackPanel();
        foreach (var row in rows) panel.Children.Add(row);
        return new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(12),
            BorderBrush = Brush("#E8E9EF"), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 20), Child = panel
        };
    }

    private static Border Row(string title, string? description, UIElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 14, Foreground = Brush("#303542") });
        if (!string.IsNullOrEmpty(description))
            labels.Children.Add(new TextBlock
            {
                Text = description, FontSize = 11, Foreground = Brush("#8A90A0"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0)
            });
        grid.Children.Add(labels);
        control.SetValue(Grid.ColumnProperty, 1);
        if (control is FrameworkElement fe) fe.Margin = new Thickness(18, 0, 0, 0);
        grid.Children.Add(control);
        return new Border
        {
            Padding = new Thickness(18, 15, 18, 15),
            BorderBrush = Brush("#EEEFF3"), BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid
        };
    }

    private static Border Badge(string text) => new()
    {
        Background = Brush("#F1EFF8"), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 5),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = Brush("#7667A8") }
    };

    private static TextBlock KeyText(string text) => new()
    {
        Text = text, FontSize = 13, Foreground = Brush("#6E6786"), VerticalAlignment = VerticalAlignment.Center
    };

    internal void OpenGeneralPage() => SelectPage(PageGeneral);

    // ---- 自测访问器（--theme-switch-test / --demo-settings-pages）----
    internal int DemoPageCount => _pageNames.Length;
    internal string DemoPageTitle => _pageTitle.Text;
    internal void DemoPickAccent(string id) => PickAccent(id);
    internal string DemoNavColor => (_navButtons[_selectedPage].Background as SolidColorBrush)?.Color.ToString() ?? "(透明)";
    internal void OpenPageByIndex(int index) => SelectPage(Math.Clamp(index, 0, _pageNames.Length - 1));
    internal void OpenClipboardPage() => SelectPage(PageClipboard);
    internal void OpenSearchPage() => SelectPage(PageSearch);
    internal void OpenHotkeyPage() => SelectPage(PageHotkey);
    internal void OpenDataPage() => SelectPage(PageData);
    internal void OpenConnectorPage() => SelectPage(PageConnector);
    internal void OpenAboutPage() => SelectPage(PageAbout);

    /// <summary>截图用：把内容滚到指定位置</summary>
    /// <summary>演示用：数据页滚到「飞书图片认证」卡片。</summary>
    internal void ScrollToCookieCard()
    {
        if (cookieCard == null) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            cookieCard.BringIntoView();
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + 170);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal void ScrollTo(double offset) => _scroll.ScrollToVerticalOffset(offset);

    /// <summary>演示/截图用：滚到「多维表格同步」卡片顶部</summary>
    internal void ScrollToSyncCard()
    {
        if (syncCardRef == null) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            syncCardRef.BringIntoView();
            // BringIntoView 之后 VerticalOffset 要等这一轮布局结束才更新，稍后再回退一点把卡片上沿露出来
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _scroll.ScrollToVerticalOffset(Math.Max(0, _scroll.VerticalOffset - 24));
            }), System.Windows.Threading.DispatcherPriority.Background);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static Button NavButton(string text)
    {
        var b = new Button
        {
            Content = text, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(12, 2, 12, 2),
            FontSize = 14, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
        };
        b.Template = ButtonTemplate(8);
        return b;
    }

    private static Button OutlineButton(string text, Action action) => MakeButton(text, false, action);
    private static Button PrimaryButton(string text, Action action) => MakeButton(text, true, action);

    private static Button MakeButton(string text, bool primary, Action action)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(14, 8, 14, 8), FontSize = 12,
            Background = primary ? Brush(Theme.Active.Accent) : Brushes.White,
            Foreground = primary ? Brushes.White : Brush(Theme.Active.Ink),
            BorderBrush = primary ? Brush(Theme.Active.Accent) : Brush(Theme.Active.Line),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };
        b.Template = ButtonTemplate(8);
        b.Click += (_, _) => action();
        return b;
    }

    private static ControlTemplate ButtonTemplate(double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}






