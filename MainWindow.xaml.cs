using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ChatSnippet.Services;
using ChatSnippet.Views;
using WF = System.Windows.Forms;

namespace ChatSnippet;

/// <summary>隐藏主窗口：承担托盘图标、全局热键、面板调度</summary>
public partial class MainWindow : Window
{
    private CardStore _store = null!;
    private SearchPanel? _panel;
    private WF.NotifyIcon? _tray;
    private readonly AppSettings _settings = AppSettings.Load();

    private const int HotkeyId = 0x3000;
    private const uint ModAlt = 0x0001;
    private const uint VkS = 0x53;
    private const int WmHotkey = 0x0312;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public MainWindow()
    {
        InitializeComponent();
        _store = new CardStore();
        _panel = new SearchPanel(_store);
        _panel.SetReadMode(_settings.ReadMode);
        _panel.RestoreNavState(_settings);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        InitTray();
        HotkeyRegistered = RegisterHotKey(hwnd, HotkeyId, _settings.HotkeyModifiers, _settings.HotkeyKey);
        if (!HotkeyRegistered)
        {
            App.Log($"快捷键注册失败: {_settings.HotkeyDisplay()}（可能被占用）");
            NotifyHotkeyConflict();
        }
        StartSyncTimer(checkImmediately: true);
    }

    /// <summary>全局热键当前是否真的抢到了（被别的软件占用时为 false，面板只能靠悬浮球/托盘打开）</summary>
    internal bool HotkeyRegistered { get; private set; }

    /// <summary>启动时热键被占用：弹一次托盘气泡告诉用户去哪改，别让人以为程序没反应</summary>
    private void NotifyHotkeyConflict()
    {
        try
        {
            _tray?.ShowBalloonTip(8000, "速卡：快捷键被占用了",
                $"{_settings.HotkeyDisplay()} 已被其他软件占用，面板暂时呼不出来（可以点右下角悬浮球）。" +
                "\n到「设置 → 快捷键」换一个组合键即可。",
                WF.ToolTipIcon.Warning);
        }
        catch (Exception ex) { App.Log("热键冲突提示失败: " + ex.Message); }
    }

    // ---------- 飞书多维表格定时同步（v1.2.21，v1.2.58 改为「到点只查、点一下才落地」） ----------

    private System.Windows.Threading.DispatcherTimer? _syncTimer;
    private bool _syncing;
    private bool _checking;
    private bool _hasPendingSync;

    /// <summary>自测用：面板同步按钮上是否已经打上「有更新」的红点</summary>
    internal bool HasPendingSyncForTest => _hasPendingSync;

    private void StartSyncTimer(bool checkImmediately = false)
    {
        _syncTimer?.Stop();
        _syncTimer = null;
        if (!_settings.FeishuSyncEnabled || !_settings.FeishuBitableConfigured || !_settings.FeishuConnected) return;
        var minutes = AppSettings.NormalizeSyncMinutes(_settings.FeishuSyncMinutes);
        _syncTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        _syncTimer.Tick += (_, _) => _ = CheckFeishuUpdatesAsync();
        _syncTimer.Start();
        if (checkImmediately) _ = CheckFeishuUpdatesAsync();
    }

    /// <summary>设置页改了同步配置后立即生效（不在保存设置时立刻打网络请求）</summary>
    internal void ApplySyncSettings() => StartSyncTimer();

    /// <summary>
    /// 到点只做「检查」：拉一遍正式表的元信息算差量，不下载图片、不写本地库。
    /// 有变化就把面板同步按钮标红（小红点），等用户自己点开预览决定同步哪些。
    /// </summary>
    internal async Task CheckFeishuUpdatesAsync()
    {
        if (_checking || _syncing) return;
        if (!_settings.FeishuSyncEnabled) return;
        if (!_settings.FeishuConnected || !_settings.FeishuBitableConfigured) return;
        _checking = true;
        try
        {
            var (items, scanned, error) = await Services.FeishuBitable.FetchAsync(_settings, _store, checkOnly: true);
            if (error.Length > 0)
            {
                App.Log("飞书定时检查失败：" + error);
                return;
            }
            var has = items.Count > 0;
            App.Log(has
                ? $"飞书定时检查：正式表 {scanned} 条，有 {items.Count} 条更新，已在面板同步按钮上打红点"
                : $"飞书定时检查：正式表 {scanned} 条，没有新内容");
            SetSyncPending(has);
        }
        catch (Exception ex)
        {
            App.Log("飞书定时检查异常：" + ex.Message);
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>点亮/熄灭面板同步按钮上的「有更新」小红点</summary>
    internal void SetSyncPending(bool pending)
    {
        _hasPendingSync = pending;
        _panel?.ShowSyncPending(pending);
    }

    /// <summary>
    /// 批量上传：表里没有的新卡写一行，本地改过、表里还是旧版本的卡覆盖同一行
    /// （首页按钮与设置页按钮共用这一份实现）。返回给用户看的结果文案；用户点了取消就返回空串。
    /// </summary>
    internal async Task<string> UploadAllToFeishuAsync(bool autoConfirm = false)
    {
        if (!_settings.FeishuConnected)
            return "还没填 App ID / App Secret：填好后把应用加成表格协作者就能上传，不需要扫码。";
        if (!_settings.FeishuBitableConfigured)
            return "先填正式表 table_id，才有地方写入。";
        // 待上传数不能只看本地记录号：表被清空/删行后本地还记着老记录号，会算成 0、点上去像没反应；
        // 本地改过内容但表里还是旧版本，也要算进来（否则改完卡片点批量上传同样没反应）
        int newCount, changedCount;
        _panel?.SetSyncBusy(true, "正在核对正式表…");
        try
        {
            var (n, c, waitError) = await Services.FeishuBitable.CountPendingAsync(_settings, _store);
            if (waitError.Length > 0) return "上传前先核对表里的内容：" + waitError;
            newCount = n;
            changedCount = c;
        }
        finally
        {
            _panel?.SetSyncBusy(false);
        }
        if (newCount + changedCount == 0)
            return "正式表和本地一致（记录号/卡片码对上了，内容也没比表里新），没有要上传的。";
        var parts = new List<string>();
        if (newCount > 0) parts.Add($"{newCount} 张新卡（新建一行、状态「正常」）");
        if (changedCount > 0) parts.Add($"{changedCount} 张改过的卡（覆盖表里同卡片码那一行）");
        var confirm = $"把本地 {Math.Min(newCount + changedCount, 200)} 张写入正式表？\n\n"
                      + string.Join("\n", parts) + "\n\n直接写入，不经过人工复核。";
        if (!autoConfirm && MessageBox.Show(confirm, "写入正式表", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return "";
        _panel?.SetSyncBusy(true, "正在批量上传…");
        try
        {
            var (created, updated, failed, total, error) = await Services.FeishuBitable.UploadAllAsync(_settings, _store);
            var doneParts = new List<string>();
            if (created > 0) doneParts.Add($"新建 {created} 张");
            if (updated > 0) doneParts.Add($"覆盖 {updated} 张已改动的");
            var done = doneParts.Count > 0 ? "已写入正式表：" + string.Join("，", doneParts) : "没有写入任何卡片";
            App.Log("面板批量上传：" + done + (failed > 0 ? $"，{failed} 张失败：{error}" : ""));
            RefreshCardsQuiet();
            return failed == 0
                ? done + (total >= 200 ? "（单轮上限 200，可再点一次继续）" : "")
                : $"提交 {created + updated} 张成功，{failed} 张失败：{error}";
        }
        catch (Exception ex)
        {
            App.Log("面板批量上传异常：" + ex);
            return "上传失败：" + ex.Message;
        }
        finally
        {
            _panel?.SetSyncBusy(false);
        }
    }

    /// <summary>执行一次完整同步（用户确认要全量落地时用）；quiet=true 只留日志</summary>
    internal async Task RunFeishuSyncAsync(bool quiet)
    {
        if (_syncing) return;
        if (!_settings.FeishuConnected || !_settings.FeishuBitableConfigured)
        {
            if (!quiet) App.Log("飞书同步跳过：连接器或表格配置不完整");
            return;
        }
        _syncing = true;
        _panel?.SetSyncBusy(true, quiet ? "正在后台同步…" : "正在同步中…");
        try
        {
            var result = await Services.FeishuBitable.SyncAsync(_settings, _store);
            if (result.Ok)
            {
                App.Log($"飞书同步完成：{result.Summary}");
                if (result.Created > 0 || result.Updated > 0) RefreshCardsQuiet();
                SetSyncPending(false);
            }
            else
            {
                App.Log("飞书同步失败：" + result.Error);
            }
        }
        catch (Exception ex)
        {
            App.Log("飞书同步异常：" + ex.Message);
        }
        finally
        {
            _syncing = false;
            _panel?.SetSyncBusy(false);
        }
    }

    /// <summary>
    /// 手动同步（不管有没有开定时检查）：先拉差量，弹窗让人勾选，只同步选中的那些。
    /// 返回给面板/设置页的提示文案。
    /// </summary>
    internal async Task<string> PreviewFeishuSyncAsync()
    {
        if (_syncing) return "正在同步，请稍候。";
        if (!_settings.FeishuConnected) return "还没有连接飞书账号。";
        if (!_settings.FeishuBitableConfigured) return "请先填写正式表 app_token 与 table_id。";
        _syncing = true;
        try
        {
            var (items, scanned, error) = await Services.FeishuBitable.FetchAsync(_settings, _store);
            if (error.Length > 0) return "读取失败：" + error;
            if (items.Count == 0)
            {
                _settings.FeishuLastSyncAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                _settings.Save();
                SetSyncPending(false);
                return $"正式表 {scanned} 条记录，没有需要同步的新内容。";
            }
            var window = new Views.SyncPreviewWindow(items, _store, this);
            window.ShowDialog();
            _settings.FeishuLastSyncAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            _settings.Save();
            SetSyncPending(false);
            return $"正式表 {scanned} 条记录，列出 {items.Count} 条变更供勾选。";
        }
        catch (Exception ex)
        {
            App.Log("飞书预览同步异常：" + ex.Message);
            return "同步异常：" + ex.Message;
        }
        finally
        {
            _syncing = false;
            _panel?.SetSyncBusy(false);
        }
    }

    /// <summary>应用当前快捷键设置：先注销旧热键再注册新热键，返回是否成功</summary>
    internal bool ApplyHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        UnregisterHotKey(hwnd, HotkeyId);
        HotkeyRegistered = RegisterHotKey(hwnd, HotkeyId, _settings.HotkeyModifiers, _settings.HotkeyKey);
        return HotkeyRegistered;
    }

    internal CardStore Store => _store;

    internal SearchPanel? Panel => _panel;
    /// <summary>自测用：当前是否正在同步</summary>
    internal bool SyncingForTest => _syncing;
    internal AppSettings Settings => _settings;

    internal void RefreshCards()
    {
        _store.Reload();
        _panel?.RefreshFromHost();
    }

    /// <summary>后台识别写回文字后调用：面板隐藏时刷新，可见时不打断用户正在输入</summary>
    internal void RefreshCardsQuiet()
    {
        _store.Reload();
        if (_panel is { IsVisible: false }) _panel.RefreshFromHost();
    }

    internal void OpenSettings() => new SettingsWindow(_settings, this).Show();

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            TogglePanel();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void TogglePanel()
    {
        if (_panel == null) return;
        if (_panel.IsVisible) _panel.HideSearch();
        else
        {
            HideBalloon();
            _panel.ShowAtCursor();
        }
    }

    // ---------- 迷你悬浮球 ----------

    private BalloonWindow? _balloon;

    internal void ShowBalloon()
    {
        if (!_settings.ShowBalloon) return; // 设置里关掉悬浮球后不再弹
        if (_panel is { IsVisible: true }) return;
        if (PasteQueue.Active) return; // 自动粘贴临时隐藏面板期间不弹球
        if (_balloon is { IsVisible: true }) return;
        // 每次都新建窗口：同一个 AllowsTransparency 窗口反复 Hide/Show，
        // 偶尔会撞上「VisualTarget 的根 Visual 不能具有父级」而崩掉（WPF 已知问题）。
        var b = new BalloonWindow(this);
        b.Closed += (_, _) => { if (ReferenceEquals(_balloon, b)) _balloon = null; };
        _balloon = b;
        // 从托盘消息里同步 Show 容易重入，挪到下一次空闲再弹
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(_balloon, b)) return;
            try { b.ShowAtLastPosition(); }
            catch (Exception ex) { App.Log("悬浮球显示失败: " + ex.Message); }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>设置页切换「显示悬浮球」后立即生效（v1.2.9）</summary>
    internal void ApplyBalloonSetting(bool show)
    {
        if (!show) { HideBalloon(); return; }
        if (_panel is { IsVisible: true }) return;
        ShowBalloon();
    }

    /// <summary>设置页切换「阅读模式」后立即生效（v1.2.13）：双击改为打开只读阅览框</summary>
    internal void ApplyReadMode(bool on) => _panel?.SetReadMode(on);

    internal void HideBalloon()
    {
        var b = _balloon;
        _balloon = null;
        if (b == null) return;
        try { b.Close(); } catch { /* 已关闭时忽略 */ }
    }

    /// <summary>诊断用：悬浮球当前是否可见</summary>
    internal bool HasBalloon => _balloon is { IsVisible: true };

    internal void OpenPanelFromBalloon()
    {
        HideBalloon();
        _panel?.ShowAtCursor();
    }

    /// <summary>诊断用：直接呼出搜索面板并返回实例（截图核对界面）</summary>
    internal SearchPanel? DemoShowPanel()
    {
        HideBalloon();
        _panel?.ShowAtCursor();
        return _panel;
    }

    private void InitTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("打开搜索面板", null, (_, _) => TogglePanel());
        menu.Items.Add("新建卡片", null, (_, _) => OpenEditor(null));
        menu.Items.Add("设置（快捷键）", null, (_, _) => OpenSettings());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());

        _tray = new WF.NotifyIcon
        {
            Icon = App.LoadTrayIcon(),
            Text = App.DisplayNameFull,
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => TogglePanel();
    }

    internal void OpenEditor(Card? card)
    {
        var isNew = card == null;
        var editor = new RichCardEditor(_store, card);
        // 编辑器保存/删除后实时刷新面板，锁定状态下也能立即看到新卡片
        editor.Closed += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _store.Reload();
            // 新建：清掉搜索词与筛选并选中这张新卡，避免"保存了却看不见"
            if (isNew && editor.Result is { Id: > 0 } created) _panel?.RevealNewCard(created.Id);
            else _panel?.RefreshFromHost();
        }));
        editor.Show();
        editor.Activate();
    }

    private void ExitApp()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(hwnd, HotkeyId);
        }
        catch { /* 进程退出中，忽略 */ }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Application.Current.Shutdown();
    }

    internal Card? LastDemoCard { get; private set; }

    /// <summary>追加一张图文混排富文本演示卡（--demo-rich 参数触发）</summary>
    internal void SeedRichDemo()
    {
        // 去重：同名演示卡只保留一张
        foreach (var old in _store.Cards.Where(c => c.Title == "示例：活动通知（图文混排）").ToList())
            _store.Delete(old.Id);

        var doc = new System.Windows.Documents.FlowDocument();
        doc.Blocks.Add(new System.Windows.Documents.Paragraph(
            new System.Windows.Documents.Run("大家好，最新活动安排如下，请查收：")));

        // 图片插在段落中间：前文 + 图片 + 后文
        var p2 = new System.Windows.Documents.Paragraph();
        p2.Inlines.Add(new System.Windows.Documents.Run("活动海报："));
        var bold = new System.Windows.Documents.Run("（本周六）") { FontWeight = FontWeights.Bold };
        p2.Inlines.Add(bold);
        var imgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "demo_poster.png");
        if (!File.Exists(imgPath))
            imgPath = @"C:\Users\demo\DoubaoWork\chats\2026-12-26\new-chat-5\shot_panel8.png";
        if (File.Exists(imgPath))
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(imgPath, UriKind.Absolute);
            bmp.EndInit();
            var img = new System.Windows.Controls.Image
            {
                Source = bmp,
                Width = Math.Min(480, bmp.Width),
                Stretch = System.Windows.Media.Stretch.Uniform
            };
            p2.Inlines.Add(new System.Windows.Documents.InlineUIContainer(img));
        }
        p2.Inlines.Add(new System.Windows.Documents.Run("  ↑ 海报如上，转发时请保留。"));
        doc.Blocks.Add(p2);

        var p3 = new System.Windows.Documents.Paragraph();
        p3.Inlines.Add(new System.Windows.Documents.Run("报名入口："));
        var link = new System.Windows.Documents.Hyperlink(
            new System.Windows.Documents.Run("点击打开报名页面"))
        { NavigateUri = new Uri("https://example.com") };
        p3.Inlines.Add(link);
        doc.Blocks.Add(p3);

        var list = new System.Windows.Documents.List { MarkerStyle = TextMarkerStyle.Decimal };
        foreach (var t in new[] { "时间：本周六 14:00-17:00", "地点：社区活动中心二楼", "联系人：示例用户" })
            list.ListItems.Add(new System.Windows.Documents.ListItem(
                new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(t))));
        doc.Blocks.Add(list);

        // 代码块示例：等宽 + 灰底
        var codeRun = new System.Windows.Documents.Run("int total = price * count;")
        {
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 12,
            Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xF2, 0xF3, 0xF5))
        };
        doc.Blocks.Add(new System.Windows.Documents.Paragraph(codeRun));

        var card = new Card
        {
            Title = "示例：活动通知（图文混排）",
            Cat1 = "示例",
            KeywordsRaw = "活动 海报 通知 报名",
            RichXaml = RichTextConverter.Serialize(doc),
            PlainText = RichTextConverter.ToPlainText(doc),
            UpdatedAt = DateTime.Now
        };
        _store.Save(card);
        _store.Reload();
        LastDemoCard = card;
    }

    /// <summary>图标统一由 Assets\app.ico 提供（托盘取 32 寸），不再运行时画字</summary>
    private static System.Drawing.Icon MakeIcon() => App.LoadTrayIcon();
}


