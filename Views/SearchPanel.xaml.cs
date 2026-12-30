using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ChatSnippet.Services;
using WF = System.Windows.Forms;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace ChatSnippet.Views;

/// <summary>热键搜索面板：弹出在鼠标旁，卡片化结果，一键复制</summary>
public partial class SearchPanel : Window
{
    private readonly CardStore _store;
    private MainWindow? _owner;
    private readonly System.Windows.Threading.DispatcherTimer _statusTimer = new()
    {
        Interval = TimeSpan.FromSeconds(2)
    };

    // ---------- v1.2.17 搜索流畅化：输入去抖 + 结果分页 ----------

    private readonly System.Windows.Threading.DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(120)
    };

    /// <summary>每次刷新先只铺这么多张，滚动到底部再追加，避免几百张卡一次性布局</summary>
    private int _pageSize = 12;

    private readonly System.Collections.ObjectModel.ObservableCollection<Card> _cardView = new();

    private List<Card> _cardResult = new();
    private int _shownCards;

    // ---------- v1.2.18 长结果窗口回收：实现中的卡片张数封顶，几百上千张也不会越滚越吃内存 ----------

    /// <summary>同时存在（已实现控件）的卡片上限；超过就从顶上收掉一批，滚动位置同步下移，观感不跳</summary>
    private int _winCap = 120;

    /// <summary>_cardView[0] 对应 _cardResult 里的绝对下标（>0 表示前面已有卡片被回收）</summary>
    private int _winStart;

    /// <summary>每张卡片实测高度（含外边距），回收后用它算出被收掉的高度</summary>
    private readonly Dictionary<long, double> _cardH = new();

    /// <summary>还没量过的卡片按这个平均高度估（滚到底判断和占位都靠它）</summary>
    private double _avgH = 158;

    /// <summary>WrapPanel 当前一行排几张，回收必须按整行对齐，否则后面的行会错位重排</summary>
    private int _cols = 2;

    /// <summary>回收/补回时自己改滚动位置，避免 ScrollChanged 递归进来又续页</summary>
    private bool _shifting;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, bool attach);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    public SearchPanel(CardStore store)
    {
        InitializeComponent();
        _store = store;
        SearchBox.TextChanged += (_, _) => { UpdateSearchChrome(); ScheduleRefresh(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RefreshCards(); };
        CardsList.ItemsSource = _cardView;
        ListScroll.ScrollChanged += ListScroll_ScrollChanged;
        UpdateSearchChrome();
        RefreshChipVisual();
        _statusTimer.Tick += (_, _) => UpdateCountStatus();
        Deactivated += (_, _) => { if (!_pinned) HideSearch(); };

        // 卡片宽度按列表可用宽度自动算：收起分类导航后列表变宽，卡片跟着铺满，不留一大片空白
        CardsList.Tag = 292d;
        ClipList.Tag = 292d;
        CardsList.SizeChanged += (_, _) => UpdateListCardWidth(CardsList);
        ClipList.SizeChanged += (_, _) => UpdateListCardWidth(ClipList);

        // 界面调参（v1.2.68）：存档里的卡片几何/字号先落到窗口资源上，模板里都是 DynamicResource，直接就位
        Services.UiTuner.ApplyResources(Resources);
        Services.UiTuner.ApplyAccent();
        if (Math.Abs(Services.UiTuner.PanelHeight - 620) > .5) Height = Services.UiTuner.PanelHeight;
        if (Math.Abs(Services.UiTuner.PanelWidth - 580) > .5)
        {
            Width = Services.UiTuner.PanelWidth;
            _windowWidthWithNav = Width;
        }
    }

    /// <summary>
    /// 按列表实际宽度决定卡片宽：能排两列就两列均分，排不下就一列。
    /// 每张卡自己带 12px 右外边距（模板里写死），所以「能放几列」要按 Width+12 算，
    /// 否则算出来的宽度多出 12px，两列挤成一列、单列也会横向溢出被裁掉右边一截。
    /// 再留出 10px 给右侧滚动条：面板的滚动条是细条，会压在内容上面，
    /// 卡片宽度贴着列表右边界时右边框正好被它盖住（窗口收到最窄时最明显）。
    /// 宽度写进 ListBox.Tag，模板里绑过去。
    /// </summary>
    private static void UpdateListCardWidth(ListBox list)
    {
        var avail = list.ActualWidth - 10;   // 给右侧滚动条让位
        if (avail < 170) avail = list.ActualWidth;
        if (avail < 140) return;
        var gap = Math.Max(0, Services.UiTuner.CardGap);   // 卡片自身右外边距，也是列间距（调参窗可改）
        var maxCardW = Services.UiTuner.CardMaxWidth;
        var maxCols = Math.Clamp(Services.UiTuner.MaxCols, 1, 2);
        const double minCol = 240;
        var cols = Math.Min(maxCols, Math.Max(1, (int)Math.Floor((avail + gap) / (minCol + gap))));
        if (cols == 2 && Math.Floor(avail / 2) - gap - 1 < minCol) cols = 1; // 每列不到 240 就别硬塞两列
        var w = Math.Floor(avail / cols) - gap - 1;
        if (w > maxCardW) w = maxCardW;          // 单列也不横贯整个宽面板（调参窗可改）
        if (w < 160) w = 160;                    // 极窄兜底，至少还能看清标题
        if (list.Tag is double old && Math.Abs(old - w) < 1) return;
        list.Tag = w;
    }

    // ---------- 剪切板历史（与卡片模块完全隔离） ----------

    private ClipStore? _clipStore;
    private ClipItem? _ctxClip;

    // ---------- 阅读模式（v1.2.13）：双击不复制，改为打开只读阅览框 ----------

    private bool _readMode;

    internal bool ReadMode => _readMode;

    /// <summary>由主窗口按设置切换；开启后双击只打开阅览框，复制必须点列表里的按钮</summary>
    public void SetReadMode(bool on)
    {
        _readMode = on;
        HintRight.Text = on
            ? "阅读模式 · 双击查看全文 · 复制点按钮 · ↑↓ 选择 · Esc 关闭"
            : "双击复制 · ↑↓ 选择 · Esc 关闭 · Alt+S 呼出";
    }

    /// <summary>由主窗口注入剪切板库；未注入时「剪切板」筛选显示空列表</summary>
    public void AttachClipStore(ClipStore store)
    {
        _clipStore = store;
        ClipWatcher.ItemsChanged += OnClipChanged;
    }

    // ---------- 分类导航折叠（v1.2.61）：Ctrl+B 或两侧按钮一键收起，列表随之占满 ----------

    private bool _navCollapsed;
    private double _navWidth = 184;

    /// <summary>收起导航前的窗口宽度：展开时按这个加回来，保证卡片区宽度前后一致</summary>
    private double _windowWidthWithNav;

    private const double WindowMinWidthExpanded = 560;
    private const double WindowMinWidthCollapsed = 380;
    private const double WindowMaxWidth = 940;

    /// <summary>自测用：当前是否收起了分类导航</summary>
    internal bool NavCollapsedForTest => _navCollapsed;

    /// <summary>自测用：导航列当前宽度</summary>
    internal double NavWidthForTest => NavCol.ActualWidth;

    /// <summary>自测用：折叠后那个「展开导航」按钮是否露出</summary>
    internal bool NavOpenVisibleForTest => NavOpenBtn.Visibility == Visibility.Visible;

    /// <summary>自测用：卡片列表实际可用宽度 / 当前算出的卡片宽 / 实际排出来的列数</summary>
    internal double ListWidthForTest => CardsList.ActualWidth;
    internal double ListCardWidthForTest => CardsList.Tag is double d ? d : 0;
    internal int ListCardColsForTest => ListCardWidthForTest > 0
        ? Math.Max(1, (int)Math.Floor((CardsList.ActualWidth + 12) / (ListCardWidthForTest + 12)))
        : 0;

    /// <summary>启动时按设置恢复：上次收着就继续收着，展开宽度用上次拖出来的</summary>
    internal void RestoreNavState(AppSettings s)
    {
        if (s.NavWidth >= 130 && s.NavWidth <= 300) _navWidth = s.NavWidth;
        ApplyNavCollapsed(s.NavCollapsed, save: false, resizeWindow: false);
    }

    /// <summary>
    /// 收起 / 展开左侧分类导航。
    /// 收起时导航列与分隔条一起压成 0，并且**把窗口本身做窄同样多**（右边界不动），
    /// 这样「收起导航」等于少占一块屏幕，而不是把空出来的宽度让卡片撑开；
    /// 展开时再把那段宽度加回来，卡片区宽度前后一致，不会一会裁切一会变宽。
    /// 收起后搜索框最左边会露出一个「展开导航」按钮，不至于把人关在里面。
    /// </summary>
    /// <param name="resizeWindow">启动恢复设置时传 false：那时窗口还没显示，不动位置与宽度</param>
    internal void ApplyNavCollapsed(bool collapsed, bool save = true, bool resizeWindow = true)
    {
        var wasCollapsed = _navCollapsed;
        var navSpan = (NavCol.ActualWidth >= 130 ? NavCol.ActualWidth : _navWidth) + 8; // 导航列 + 分隔条
        _navCollapsed = collapsed;
        if (collapsed)
        {
            if (NavCol.ActualWidth >= 130) _navWidth = NavCol.ActualWidth; // 记下收起前的实际宽度，展开时原样还回去
            NavCol.MinWidth = 0;
            NavCol.Width = new GridLength(0);
            NavSplitCol.Width = new GridLength(0);
            NavPane.Visibility = Visibility.Collapsed;
            NavSplitter.Visibility = Visibility.Collapsed;
            NavOpenBtn.Visibility = Visibility.Visible;
            ListCol.MinWidth = 220;               // 放宽卡片区下限，窗口才收得下去
            MinWidth = WindowMinWidthCollapsed;
        }
        else
        {
            NavCol.MinWidth = 130;
            NavCol.Width = new GridLength(Math.Clamp(_navWidth, 130, 300));
            NavSplitCol.Width = new GridLength(8);
            NavPane.Visibility = Visibility.Visible;
            NavSplitter.Visibility = Visibility.Visible;
            NavOpenBtn.Visibility = Visibility.Collapsed;
            ListCol.MinWidth = 308;
            MinWidth = WindowMinWidthExpanded;
        }

        // 窗口跟着收 / 放：右边界钉住不动，看起来是「左栏去哪儿了」，而不是整块面板乱跳
        if (resizeWindow && IsLoaded && wasCollapsed != collapsed)
            ResizeWindowForNav(collapsed, navSpan);

        if (save && Host?.Settings is { } st)
        {
            st.NavCollapsed = collapsed;
            st.NavWidth = _navWidth;
            st.Save();
        }
    }

    /// <summary>收起导航同时把窗口做窄 navSpan；展开时加回去。窗口左右边界按屏幕可用区夹住</summary>
    private void ResizeWindowForNav(bool collapsed, double navSpan)
    {
        var cur = Width > 0 ? Width : ActualWidth;
        if (cur <= 0) return;
        double target;
        if (collapsed)
        {
            _windowWidthWithNav = cur;
            target = Math.Max(WindowMinWidthCollapsed, cur - navSpan);
        }
        else
        {
            var basis = _windowWidthWithNav > 0 ? Math.Max(cur, _windowWidthWithNav) : cur;
            target = Math.Min(WindowMaxWidth, basis + navSpan);
        }
        if (Math.Abs(target - cur) < 1) return;
        var wa = SystemParameters.WorkArea;
        var left = Left + (cur - target);     // 右边界不动
        if (left < wa.Left) left = wa.Left;   // 挤到屏幕左边缘就停下，不往外跑
        Left = left;
        Width = target;
    }

    private void NavToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplyNavCollapsed(!_navCollapsed);
        if (!_navCollapsed) SearchBox.Focus();
    }

    /// <summary>导航「…」菜单里的「收起分类导航」：只收，不来回切</summary>
    private void NavCollapseMenu_Click(object sender, RoutedEventArgs e) => ApplyNavCollapsed(true);

    /// <summary>拖动分隔条后把宽度记进设置，下次打开还是这个宽度</summary>
    private void NavSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (NavCol.ActualWidth >= 130) _navWidth = NavCol.ActualWidth;
        if (Host?.Settings is { } st)
        {
            st.NavWidth = _navWidth;
            st.Save();
        }
    }

    private void OnClipChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnClipChanged));
            return;
        }
        if (_typeFilter == "clip") RefreshCards();
    }

    /// <summary>输入停顿 120ms 才真正刷新：快速连打或连续退格时不会每次按键都重建列表</summary>
    private void ScheduleRefresh()
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    // ---------- 自测用只读访问器（分页与增量同步的正确性核对） ----------

    internal List<long> BenchViewIds() => _cardView.Select(c => c.Id).ToList();
    internal List<long> BenchResultIds() => _cardResult.Select(c => c.Id).ToList();
    internal int BenchShown => _shownCards;
    internal int BenchPageCount => _pageSize;
    internal void BenchExtend() => ExtendCards();

    // v1.2.18 窗口回收的自测入口
    internal int BenchWindowStart => _winStart;
    internal int BenchRealized => _cardView.Count;
    internal int BenchWinCap => _winCap;
    internal void BenchScrollBottom() => ExtendCards();
    internal void BenchScrollTop() => PrependChunk();

    /// <summary>自测用：临时调整每页张数，量不同分页大小下的布局耗时</summary>
    internal void BenchPageSize(int n)
    {
        _pageSize = Math.Max(4, n);
        RefreshCards();
    }

    /// <summary>立即刷新（诊断与自测路径用，跳过等待）</summary>
    internal void FlushSearch()
    {
        _searchDebounce.Stop();
        RefreshCards();
    }

    /// <summary>滚到接近底部追加一页；真正往上滚到已加载的最前面时，把回收掉的补回来</summary>
    private void ListScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_shifting) return;
        if (_typeFilter == "clip" || CardsList.Visibility != Visibility.Visible) return;

        // 自己回收时改过滚动位置，这一帧的偏移变化不算用户操作
        var goingDown = e.VerticalChange > 0.5 || e.ExtentHeightChange > 0.5;
        var goingUp = e.VerticalChange < -0.5 && e.ExtentHeightChange <= 0.5;

        // 向下：离底 240px 内再铺一页
        if (goingDown
            && ListScroll.VerticalOffset + ListScroll.ViewportHeight >= ListScroll.ExtentHeight - 240
            && _shownCards < _cardResult.Count)
        {
            ExtendCards();
            TopUpIfShort();
            return;
        }

        // 向上：到顶且前面还有回收掉的卡片，补回来一批
        if (goingUp && ListScroll.VerticalOffset < 240 && _winStart > 0)
        {
            PrependChunk();
        }
    }

    /// <summary>面板很高、一页没填满时继续补，直到撑满可视区或结果用完</summary>
    private void TopUpIfShort()
    {
        if (_shownCards >= _cardResult.Count) return;
        if (ListScroll.ExtentHeight > ListScroll.ViewportHeight) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_shownCards < _cardResult.Count && ListScroll.ExtentHeight <= ListScroll.ViewportHeight)
            {
                ExtendCards();
                TopUpIfShort();
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ExtendCards(int page = 0)
    {
        if (page <= 0) page = _pageSize;
        _shownCards = Math.Min(_cardResult.Count, _shownCards + page);
        SyncCardView();
        TrimTopIfNeeded();
        UpdateCountStatus();
    }

    /// <summary>
    /// 窗口里的卡片超过上限时，把最前面一批收掉：先量出它们占的高度，
    /// 收掉后把滚动位置下移同样距离，用户看到的内容不动，但控件数和内存不再增长。
    /// </summary>
    private void TrimTopIfNeeded()
    {
        var realized = _shownCards - _winStart;
        if (realized <= _winCap) return;
        var chunk = ChunkSize();
        MeasureRealized();
        var removed = 0.0;
        while (_shownCards - _winStart > _winCap && _winStart + chunk < _shownCards)
        {
            removed += EstimateRange(_winStart, chunk);
            _winStart += chunk;
        }
        if (removed <= 0 && _winStart == 0) return;
        SyncCardView();
        ShiftScrollBy(-removed);
    }

    /// <summary>向上滚动到顶：把前面回收掉的补回来，滚动位置跟着下移，视觉上保持不动</summary>
    private void PrependChunk()
    {
        if (_winStart <= 0) return;
        var chunk = Math.Min(ChunkSize(), _winStart);
        MeasureRealized();
        var inserted = EstimateRange(_winStart - chunk, chunk);
        _winStart -= chunk;

        // 补回来的同时把尾巴按整行收掉，保证窗口张数始终不超过上限
        if (_shownCards - _winStart > _winCap)
        {
            var span = _winCap;
            span -= span % Math.Max(1, _cols);
            _shownCards = _winStart + span;
        }
        SyncCardView();
        ShiftScrollBy(inserted);
        UpdateCountStatus();
    }

    /// <summary>
    /// 回收/补回后按高度补偿滚动位置，让用户看到的内容原地不动。
    /// 改位置会触发 ScrollChanged，这里把本帧标记成「自己在动」，到下一个消息循环再解除，
    /// 免得被当成用户滚动又去续页或补回，来回顶。
    /// </summary>
    private void ShiftScrollBy(double delta)
    {
        if (Math.Abs(delta) < 0.5) return;
        _shifting = true;
        ListScroll.ScrollToVerticalOffset(Math.Max(0, ListScroll.VerticalOffset + delta));
        Dispatcher.BeginInvoke(new Action(() => _shifting = false),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>把当前已实现卡片的实测高度记下来（含外边距），并顺便校正行内列数</summary>
    private void MeasureRealized()
    {
        CardsList.UpdateLayout();
        double? firstRowY = null;
        var cols = 0;
        for (var i = 0; i < _cardView.Count; i++)
        {
            if (CardsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement fe) continue;
            if (fe.ActualHeight > 0)
            {
                var h = fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom;
                _cardH[_cardView[i].Id] = h;
                _avgH = _avgH <= 0 ? h : _avgH * 0.8 + h * 0.2;
            }
            // 第一行排了几张：用来判断回收是否按整行对齐
            var y = fe.TranslatePoint(new System.Windows.Point(0, 0), CardsList).Y;
            if (firstRowY == null) { firstRowY = y; cols = 1; }
            else if (Math.Abs(y - firstRowY.Value) < 1) cols++;
        }
        if (cols > 0) _cols = cols;
    }

    private double HeightOf(Card c) => _cardH.TryGetValue(c.Id, out var h) ? h : (_avgH > 0 ? _avgH : 158);

    /// <summary>按 WrapPanel 的列数估算一段结果占的高度：每行取这一行里最高的一张</summary>
    private double EstimateRange(int start, int count)
    {
        var cols = Math.Max(1, _cols);
        var sum = 0.0;
        for (var i = start; i < start + count && i < _cardResult.Count; i += cols)
        {
            var max = 0.0;
            for (var k = i; k < Math.Min(i + cols, start + count) && k < _cardResult.Count; k++)
                max = Math.Max(max, HeightOf(_cardResult[k]));
            sum += max;
        }
        return sum;
    }

    /// <summary>一批的张数必须是整行的倍数，否则回收后剩下的卡片会跨行错位、面板整体重排</summary>
    private int ChunkSize()
    {
        var cols = Math.Max(1, _cols);
        var chunk = Math.Max(cols, _pageSize);
        if (chunk % cols != 0) chunk = Math.Max(cols, chunk - chunk % cols);
        return chunk;
    }

    /// <summary>
    /// 把当前窗口（_cardResult[_winStart .. _shownCards]）同步到列表：
    /// 同位置同对象就保持不动，只替换变化的位置、裁掉多余尾部，容器大量复用。
    /// </summary>
    private void SyncCardView()
    {
        var target = Math.Min(_shownCards, _cardResult.Count) - _winStart;
        if (target < 0) target = 0;

        // 1) 先按 Id 删掉不在窗口里的，容器直接回收
        var keep = new HashSet<long>();
        for (var i = 0; i < target; i++) keep.Add(_cardResult[_winStart + i].Id);
        for (var i = _cardView.Count - 1; i >= 0; i--)
            if (!keep.Contains(_cardView[i].Id)) _cardView.RemoveAt(i);

        // 2) 再按目标顺序就位：已经在列表里的用 Move 换位置（不重建控件），缺的才 Insert
        for (var i = 0; i < target; i++)
        {
            var want = _cardResult[_winStart + i];
            if (i < _cardView.Count && _cardView[i].Id == want.Id)
            {
                // 同 Id 但不是同一个对象，说明卡片被改过（编辑器保存后整库重载），要换成新对象否则界面还是旧内容
                if (!ReferenceEquals(_cardView[i], want)) _cardView[i] = want;
                continue;
            }
            var from = -1;
            for (var j = i + 1; j < _cardView.Count; j++)
            {
                if (_cardView[j].Id != want.Id) continue;
                from = j;
                break;
            }
            if (from >= 0) _cardView.Move(from, i);
            else _cardView.Insert(i, want);
        }

        while (_cardView.Count > target) _cardView.RemoveAt(_cardView.Count - 1);
    }

    /// <summary>搜索框辅助元素：空时显占位提示与 Ctrl F，有内容时显清空按钮</summary>
    private void UpdateSearchChrome()
    {
        var empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        KbdHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    /// <summary>锁定后面板失焦不自动隐藏，便于连续复制多张卡</summary>
    private bool _pinned;

    private void PinBtn_Click(object sender, RoutedEventArgs e)
    {
        _pinned = !_pinned;
        RefreshPinVisual();
        PinBtn.ToolTip = _pinned ? "已锁定：失焦不隐藏；点击取消锁定" : "锁定面板：失焦不自动隐藏";
        ShowToast(_pinned ? "面板已锁定" : "已取消锁定");
        SearchBox.Focus();
    }

    /// <summary>锁定按钮配色：未锁定浅灰底、锁定后强调色浅底 + 强调色图标</summary>
    private void RefreshPinVisual()
    {
        var s = Services.Theme.Active;
        PinBtn.Background = _pinned ? Services.Theme.Solid(s.Soft) : Services.Theme.Solid("#F2F3F7");
        PinBtn.BorderBrush = Services.Theme.Solid(_pinned ? s.Accent : "#00FFFFFF");
        if (PinBtn.Template?.FindName("Ico", PinBtn) is TextBlock ico)
            ico.Foreground = Services.Theme.Solid(_pinned ? s.Ink : "#4F5666");
    }

    /// <summary>调参期间把面板「锁定」，否则调参窗一拿到焦点面板就自动隐藏，边调边看就废了</summary>
    internal void PinForTuner(bool on)
    {
        _pinned = on;
        RefreshPinVisual();
        PinBtn.ToolTip = on ? "调参中：面板暂时锁定，关掉调参窗后恢复" : "锁定面板：失焦不自动隐藏";
    }

    /// <summary>调参改了间距/列数上限/最大宽之后，列表宽度没变也要主动重算一次卡片宽</summary>
    internal void RefreshCardWidthsForTuner()
    {
        UpdateListCardWidth(CardsList);
        UpdateListCardWidth(ClipList);
    }

    /// <summary>调参窗关掉后把新的几何与字号写进资源（调参窗每改一项就会调一次）</summary>
    internal void ApplyTunerResources()
    {
        Services.UiTuner.ApplyResources(Resources);
        Services.UiTuner.ApplyAccent();
        ApplyTheme();
        RefreshCardWidthsForTuner();
    }

    private void NavTuner_Click(object sender, RoutedEventArgs e) => OpenUiTuner();

    /// <summary>打开界面调参窗（面板「…」菜单 / --dev-ui）。已经开着就拉到前面</summary>
    internal void OpenUiTuner()
    {
        if (_tuner != null && _tuner.IsLoaded)
        {
            _tuner.Activate();
            return;
        }
        if (!IsVisible) ShowAtCursor();
        PinForTuner(true);
        _tuner = new UiTunerWindow(this);
        _tuner.Closed += (_, _) =>
        {
            _tuner = null;
            PinForTuner(false);
            Services.UiTuner.Save();
        };
        // 摆在面板右边；右边放不下就摆左边，两边都不行就居中偏右
        var wa = SystemParameters.WorkArea;
        _tuner.Left = Left + ActualWidth + 14;
        if (_tuner.Left + _tuner.Width > wa.Right) _tuner.Left = Left - _tuner.Width - 14;
        if (_tuner.Left < wa.Left) _tuner.Left = Math.Max(wa.Left, wa.Right - _tuner.Width - 20);
        _tuner.Top = Math.Min(Math.Max(wa.Top, Top), wa.Bottom - _tuner.Height - 8);
        _tuner.Show();
        _tuner.Activate();
    }

    private UiTunerWindow? _tuner;

    /// <summary>主题切换后刷新代码里设置的画刷（DynamicResource 那部分会自动更新）</summary>
    internal void ApplyTheme()
    {
        RefreshChipVisual();
        RefreshPinVisual();
    }

    /// <summary>空白处按住左键拖动面板（输入框/按钮/列表项自身处理点击，不触发拖动）</summary>
    private void Panel_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* 非拖动状态忽略 */ }
        }
    }

    /// <summary>宿主主窗口（托盘/编辑器调度），延迟解析：构造期 Application.MainWindow 可能尚未赋值</summary>
    private MainWindow Host => _owner ??= Application.Current.MainWindow as MainWindow
        ?? throw new InvalidOperationException("主窗口未初始化");

    /// <summary>在鼠标位置附近弹出；鼠标物理坐标做 DPI 换算，AttachThreadInput 提升前台激活权限</summary>
    public void ShowAtCursor()
    {
        // 屏幕物理像素 → WPF 设备无关像素（DIP）
        var src = PresentationSource.FromVisual(Host) ?? PresentationSource.FromVisual(this);
        var fromDevice = src?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var cp = WF.Cursor.Position;
        var p = fromDevice.Transform(new System.Windows.Point(cp.X, cp.Y));
        var wa = WF.Screen.FromPoint(cp).WorkingArea; // 物理像素
        var waLT = fromDevice.Transform(new System.Windows.Point(wa.Left, wa.Top));
        var waRB = fromDevice.Transform(new System.Windows.Point(wa.Right, wa.Bottom));

        Left = p.X + 24;
        Top = p.Y - 90;
        if (Left + Width > waRB.X) Left = p.X - Width - 24;
        if (Top + Height > waRB.Y) Top = waRB.Y - Height - 10;
        if (Left < waLT.X) Left = waLT.X;
        if (Top < waLT.Y) Top = waLT.Y;

        _store.Reload(); // 每次呼出都从数据库重载，任何途径新增的卡片立即可见
        RefreshAll();
        UpdateSyncTooltip(); // 连没连飞书、上次同步到几点，每次呼出都对一遍

        var hwnd = new WindowInteropHelper(this).Handle;
        var fg = GetForegroundWindow();
        LastForegroundHwnd = fg; // 呼出面板前的窗口（通常是聊天窗口），自动粘贴时切回它
        uint _;
        var fgThread = GetWindowThreadProcessId(fg, out _);
        var thisThread = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != thisThread && AttachThreadInput(thisThread, fgThread, true);
        try
        {
            Show();
            Activate();
        }
        finally
        {
            if (attached) AttachThreadInput(thisThread, fgThread, false);
        }
        SetForegroundWindow(hwnd);

        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        SearchBox.SelectAll();
    }

    public void HideSearch()
    {
        Hide();
        Host.ShowBalloon(); // 面板关闭后驻留迷你悬浮球，双击可重新打开
    }

    // ---------- 类型筛选 ----------

    private string _typeFilter = "";

    private bool MatchType(Card c) => _typeFilter switch
    {
        "" => true,
        "fav" => c.Favorite,
        "rich" => c.TypeIsRich,                                          // 真带格式才算富文本
        "text" => !c.TypeIsRich && !c.HasImage,                          // 纯文字、且没有图
        _ => true
    };

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        _typeFilter = ((Button)sender).Tag as string ?? "";
        RefreshChipVisual();
        RefreshCards();
    }

    /// <summary>面板顶部的「同步」：现在永远先弹预览清单，勾选哪条才同步哪条（v1.2.58 起）</summary>
    private bool _syncNowBusy;

    // ---------- 同步进行中的视觉反馈：按钮换配色 + 顶部「正在同步中…」 ----------

    private Storyboard? _syncBusySpin;
    private bool _syncBusyShown;

    /// <summary>自测用：同步中提示是否可见</summary>
    internal bool SyncBusyHintForTest => SyncBusyHint.Visibility == Visibility.Visible;

    /// <summary>自测用：同步按钮上的忙碌标记</summary>
    internal string SyncBtnTagForTest => SyncBtn.Tag as string ?? "";

    /// <summary>自测用：把同步按钮强制显示出来（演示机没配飞书时它默认是折叠的）</summary>
    internal void ShowSyncBtnForTest() => SyncBtn.Visibility = Visibility.Visible;

    /// <summary>自测用：读模板里红点与底框的当前状态，确认 pending 触发真的生效</summary>
    internal string SyncDotStateForTest()
    {
        SyncBtn.ApplyTemplate();
        var dot = SyncBtn.Template?.FindName("Dot", SyncBtn) as System.Windows.Shapes.Ellipse;
        var bd = SyncBtn.Template?.FindName("Bd", SyncBtn) as Border;
        return $"dot={(dot == null ? "null" : dot.Visibility.ToString())} bg={(bd == null ? "null" : bd.Background?.ToString())}";
    }

    /// <summary>自测用：同步按钮上的「有更新」红点是否露出</summary>
    internal bool SyncPendingForTest => _syncPending;

    private bool _syncPending;

    /// <summary>
    /// 定时检查发现表里有更新：把同步按钮标红并在右上角点一个小红点，
    /// 提醒「点一下去挑要同步哪些」，但不自动落地、也不把面板弹出来。
    /// </summary>
    internal void ShowSyncPending(bool on)
    {
        _syncPending = on;
        if (!_syncBusyShown) SyncBtn.Tag = on ? "pending" : null;
        ApplySyncVisual();
        UpdateSyncTooltip();
    }

    /// <summary>
    /// 同步按钮的三种外观（常态 / 忙碌 / 有更新待拖）在这里统一画：
    /// 模板里的 DataTrigger 绑 Tag 实测取不到值，所以直接改模板元素，不再依赖触发器。
    /// </summary>
    private void ApplySyncVisual()
    {
        var tpl = SyncBtn.Template;
        SyncBtn.ApplyTemplate();
        tpl = SyncBtn.Template;
        if (tpl == null) return;
        var bd = tpl.FindName("Bd", SyncBtn) as Border;
        var ico = tpl.FindName("Ico", SyncBtn) as TextBlock;
        var dot = tpl.FindName("Dot", SyncBtn) as System.Windows.Shapes.Ellipse;
        if (_syncBusyShown)
        {
            if (bd != null)
            {
                bd.Background = (System.Windows.Media.Brush)FindResource("AccentSoftBrush");
                bd.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
            }
            if (ico != null) ico.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
            if (dot != null) dot.Visibility = Visibility.Collapsed;
        }
        else if (_syncPending)
        {
            if (bd != null)
            {
                bd.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xF0));
                bd.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB5, 0xB3));
            }
            if (ico != null) ico.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
            if (dot != null) dot.Visibility = Visibility.Visible;
        }
        else
        {
            if (bd != null)
            {
                bd.Background = SyncBtn.Background;
                bd.BorderBrush = SyncBtn.BorderBrush;
            }
            if (ico != null) ico.Foreground = new SolidColorBrush(Color.FromRgb(0x4F, 0x56, 0x66));
            if (dot != null) dot.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 同步开始/结束时调用：右上角同步按钮换成强调色并转图标，标签行中间显示「正在同步中…」。
    /// 定时同步在面板关着的时候也会走到这里，所以只改状态，不强行把面板弹出来。
    /// </summary>
    internal void SetSyncBusy(bool busy, string? text = null)
    {
        if (_syncBusyShown == busy && text == null) return;
        _syncBusyShown = busy;
        SyncBtn.Tag = busy ? "busy" : (_syncPending ? "pending" : null);
        SyncBtn.IsEnabled = !busy;
        UploadBtn.IsEnabled = !busy;
        UploadBtn.Cursor = busy ? System.Windows.Input.Cursors.AppStarting : System.Windows.Input.Cursors.Hand;
        SyncBusyText.Text = string.IsNullOrWhiteSpace(text) ? "正在同步中" : text;
        SyncBusyHint.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        KbdHint.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        if (busy)
        {
            if (_syncBusySpin == null)
            {
                var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever };
                Storyboard.SetTarget(anim, SyncBusyRot);
                Storyboard.SetTargetProperty(anim, new PropertyPath(RotateTransform.AngleProperty));
                _syncBusySpin = new Storyboard();
                _syncBusySpin.Children.Add(anim);
            }
            _syncBusySpin.Begin(SyncBusyHint, true);
        }
        else
        {
            _syncBusySpin?.Stop(SyncBusyHint);
        }
        ApplySyncVisual();
    }

    /// <summary>面板右上角的「批量上传」：把本地还没进正式表的卡片一次写进飞书（确认框在 MainWindow 里）</summary>
    private async void UploadAll_Click(object sender, RoutedEventArgs e) => await RunUploadAsync();

    /// <summary>批量上传的实际流程；自测也从这里进，走的就是按钮那条路</summary>
    internal async Task RunUploadAsync()
    {
        if (_syncNowBusy) return;
        _syncNowBusy = true;
        try
        {
            var text = await Host.UploadAllToFeishuAsync();
            if (text.Length > 0) ShowToast(text);
            RefreshCards();
        }
        catch (Exception ex)
        {
            App.Log("面板批量上传点错：" + ex);
            ShowToast("上传失败：" + ex.Message);
        }
        finally
        {
            _syncNowBusy = false;
        }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_syncNowBusy) return;
        var settings = Host.Settings;
        if (!settings.HasFeishuAppCredentials) { ShowToast("还没填飞书自建应用的 App ID / App Secret：设置 → 连接器"); return; }
        if (!settings.FeishuBitableConfigured) { ShowToast("先在设置里填正式表 app_token 与 table_id"); return; }

        _syncNowBusy = true;
        SetSyncBusy(true);
        ShowToast("正在读取飞书表格…");
        try
        {
            // v1.2.58 起不管是手动还是开了定时检查，点同步都是「先看清单再决定」：
            // 弹预览窗口列出差量，全量或挑几条由用户自己勾。
            var text = await Host.PreviewFeishuSyncAsync();
            RefreshCards();
            ShowToast(text);
        }
        catch (Exception ex)
        {
            App.Log("面板同步异常：" + ex.Message);
            ShowToast("同步异常：" + ex.Message);
        }
        finally
        {
            _syncNowBusy = false;
            SetSyncBusy(false);
            UpdateSyncTooltip();
        }
    }

    /// <summary>连了飞书才露出同步按钮；悬停能看到上次同步时间</summary>
    private void UpdateSyncTooltip()
    {
        var settings = Host.Settings;
        var ready = settings.FeishuConnected && settings.FeishuBitableConfigured;
        SyncBtn.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        UploadBtn.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        // 这里只做本地估算（不联网）；真要点上传时会先读表核对：
        // 表被清空能重传、本地改了内容的卡也会覆盖表里那一行
        var waiting = Host.Store.Cards.Count(c => !c.SourceId.StartsWith("rec", StringComparison.Ordinal));
        UploadBtn.ToolTip = waiting > 0
            ? $"批量上传：本地约 {Math.Min(waiting, 200)} 张还没进正式表，点一下先和表核对再写（改过的卡会覆盖同卡片码那一行）"
            : "批量上传：点一下先和正式表核对——表里没有的本地卡片重新写进去，本地改过的卡覆盖表里那一行";
        var tail = settings.FeishuLastSyncAt > 0
            ? "上次同步：" + DateTimeOffset.FromUnixTimeMilliseconds(settings.FeishuLastSyncAt).LocalDateTime.ToString("MM-dd HH:mm")
            : "还没同步过";
        var pending = _syncPending ? "\n表里有新内容：点一下先看清单，全量或挑几条自己定" : "";
        var auto = settings.FeishuSyncEnabled
            ? $"\n定时检查：每 {AppSettings.SyncIntervalText(settings.FeishuSyncMinutes)} 查一次，有更新会在这里点红点"
            : "";
        SyncBtn.ToolTip = "与飞书多维表格同步：先弹预览清单，勾选要同步的条目\n" + tail + pending + auto;
    }

    private void RefreshChipVisual()
    {
        var accent = Services.Theme.Active.Accent;                 // 强调色随主题（紫 / Win11 蓝）
        var clipInk = "#0E9587";                                   // 剪切板是独立模块，固定自己的青
        var off = Color.FromRgb(0x76, 0x76, 0x76);
        var map = new (Button b, string tag, FrameworkElement? ico, Color accent)[]
        {
            (ChipAll, "", ChipAllIco, Hex(accent)),
            (ChipFav, "fav", ChipFavStar, Hex(accent)),
            (ChipRich, "rich", ChipRichIco, Hex(accent)),
            (ChipText, "text", ChipTextIco, Hex(accent)),
            (ChipClip, "clip", ChipClipIco, Hex(clipInk)),
        };
        foreach (var (b, tag, ico, accentColor) in map)
        {
            var on = _typeFilter == tag;
            b.Foreground = new SolidColorBrush(on ? accentColor : off);
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            b.ApplyTemplate();   // 构造期模板还没实例化，先套用才能拿到下划线 Border
            if (b.Template.FindName("Line", b) is Border line)
                line.Background = new SolidColorBrush(on ? accentColor : Colors.Transparent);
            switch (ico)
            {
                case System.Windows.Shapes.Path p:
                    p.Stroke = new SolidColorBrush(on ? accentColor : off);
                    break;
                case TextBlock t:
                    t.Foreground = new SolidColorBrush(on ? accentColor : off);
                    break;
            }
        }
    }

    private static Color Hex(string hex) => (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    // ---------- 悬停缓慢滚动预览（纯文本 / 富文本长图统一 Canvas 动画） ----------

    private FrameworkElement? _hoverEl;

    private void Card_HoverEnter(object sender, MouseEventArgs e)
    {
        if (sender is not ListBoxItem item) return;
        StopHover();
        var canvas = FindChild<Canvas>(item, "PreviewCanvas");
        if (canvas == null || canvas.ActualWidth <= 0) return;
        var tb = FindChild<TextBlock>(item, "PreviewFull");
        var img = FindChild<System.Windows.Controls.Image>(item, "PreviewImage");
        FrameworkElement? el = null;
        double contentHeight = 0;
        if (img is { IsVisible: true, Source: not null })
        {
            el = img;
            contentHeight = img.Source.Height; // BitmapSource.Height 本身即 DIP 单位
        }
        else if (tb is { IsVisible: true })
        {
            tb.Width = canvas.ActualWidth;
            tb.Measure(new Size(tb.Width, double.PositiveInfinity));
            el = tb;
            contentHeight = tb.DesiredSize.Height;
        }
        if (el == null) return;
        var dist = contentHeight - canvas.ActualHeight;
        if (dist <= 4) return;
        _hoverEl = el;
        // 约 22px/秒缓慢下滚，滚完停留在末尾
        var anim = new DoubleAnimation(0, -dist, TimeSpan.FromSeconds(Math.Max(2, dist / 22.0)));
        el.BeginAnimation(Canvas.TopProperty, anim);
    }

    private void Card_HoverLeave(object sender, MouseEventArgs e) => StopHover();

    private void StopHover()
    {
        _hoverEl?.BeginAnimation(Canvas.TopProperty, null);
        _hoverEl = null;
    }

    private void PreviewCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Canvas c)
            foreach (var child in c.Children)
                if (child is TextBlock tb) tb.Width = c.ActualWidth;
    }

    private static T? FindChild<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        var n = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t && t.Name == name) return t;
            var r = FindChild<T>(child, name);
            if (r != null) return r;
        }
        return null;
    }

    // ---------- 边框拖拽拉伸（右边缘 / 右下角） ----------

    private bool _resizing;
    private bool _resizeBoth;
    private System.Windows.Point _resizeStart;
    private double _startW, _startH;

    private void Resize_Begin(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        _resizeBoth = el.Tag as string == "both";
        _resizeStart = e.GetPosition(this);
        _startW = Width;
        _startH = Height;
        _resizing = true;
        el.CaptureMouse();
        e.Handled = true;
    }

    private void Resize_Move(object sender, MouseEventArgs e)
    {
        if (!_resizing) return;
        var p = e.GetPosition(this);
        Width = Math.Clamp(_startW + p.X - _resizeStart.X, MinWidth, MaxWidth);
        if (_resizeBoth) Height = Math.Max(_startH + p.Y - _resizeStart.Y, MinHeight);
    }

    private void Resize_End(object sender, MouseButtonEventArgs e)
    {
        _resizing = false;
        (sender as FrameworkElement)?.ReleaseMouseCapture();
    }

    // ---------- 分类过滤 ----------

    private bool _filterActive;
    private string _f1 = "", _f2 = "", _f3 = "";
    private int _filterDepth; // 1/2/3：过滤到哪一级
    private bool _treeRebuilding;

    private bool MatchFilter(Card c)
    {
        if (!MatchType(c)) return false;
        if (!_filterActive) return true;
        if (c.Cat1 != _f1) return false;
        if (_filterDepth >= 2 && c.Cat2 != _f2) return false;
        if (_filterDepth >= 3 && c.Cat3 != _f3) return false;
        return true;
    }

    private void CatTree_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_treeRebuilding) return;
        if (CatTree.SelectedItem is CatNode n)
        {
            _filterActive = true;
            _f1 = n.C1; _f2 = n.C2; _f3 = n.C3;
            _filterDepth = n.Level;
            AllBtn.IsChecked = false;   // 导航项互斥：选了分类就取消「全部卡片」的选中态
            RefreshCards();
        }
    }

    private void AllBtn_Click(object sender, RoutedEventArgs e)
    {
        AllBtn.IsChecked = true;        // ToggleButton 会自己反选，这里强制保持选中
        _filterActive = false;
        _filterDepth = 0;
        if (CatTree.SelectedItem is CatNode cur
            && CatTree.ItemContainerGenerator.ContainerFromItem(cur) is TreeViewItem curItem)
        {
            _treeRebuilding = true;
            curItem.IsSelected = false;
            _treeRebuilding = false;
        }
        RefreshCards();
    }

    private void NewCard_Click(object sender, RoutedEventArgs e) => Host.OpenEditor(null);

    // ---------- 分类导航：工具栏 + 右键菜单 ----------

    private void NavMore_Click(object sender, RoutedEventArgs e)
    {
        if (NavMoreBtn.ContextMenu is not { } menu) return;
        menu.PlacementTarget = NavMoreBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e) => SetAllExpanded(true);

    private void CollapseAll_Click(object sender, RoutedEventArgs e) => SetAllExpanded(false);

    private void RefreshList_Click(object sender, RoutedEventArgs e)
    {
        _store.Reload();
        RefreshAll();
        ShowToast("列表已刷新");
    }

    /// <summary>递归展开/折叠：先布局生成容器，再往下走一层</summary>
    private void SetAllExpanded(bool expanded)
    {
        ApplyExpanded(CatTree, expanded);
        CatTree.UpdateLayout();
        ApplyExpanded(CatTree, expanded);
    }

    private static void ApplyExpanded(ItemsControl parent, bool expanded)
    {
        parent.UpdateLayout();
        foreach (var item in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem tvi) continue;
            tvi.IsExpanded = expanded;
            if (expanded) ApplyExpanded(tvi, true);
        }
    }

    /// <summary>右键命中哪一层分类节点；点在空白处不弹菜单</summary>
    private CatNode? _ctxNode;

    private void CatTree_ContextOpening(object sender, ContextMenuEventArgs e)
    {
        _ctxNode = null;
        if (e.OriginalSource is DependencyObject src)
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is TreeViewItem { DataContext: CatNode node } item)
                {
                    _ctxNode = node;
                    item.IsSelected = true;
                    break;
                }
                if (d is TreeView) break;
            }
        }
        if (_ctxNode == null)
        {
            e.Handled = true;
            return;
        }
        var isUncategorized = string.IsNullOrWhiteSpace(_ctxNode.C1) && _ctxNode.Level == 1;
        CatMenuRename.IsEnabled = !isUncategorized;
        CatMenuClear.IsEnabled = !isUncategorized;
        CatMenuNew.Header = _ctxNode.Level switch
        {
            1 => $"在「{_ctxNode.Name}」下新建卡片",
            2 => $"在「{_ctxNode.Name}」下新建卡片",
            _ => $"在「{_ctxNode.Name}」下新建卡片"
        };
    }

    /// <summary>诊断用：打开第一张卡片的右键菜单（可同时展开「移动到分类」子菜单），返回菜单状态文本</summary>
    internal string DemoOpenCardMenu(int index, bool openMoveSubmenu)
    {
        if (CardsList.Items.Count == 0) return "FAIL 列表为空";
        index = Math.Clamp(index, 0, CardsList.Items.Count - 1);
        CardsList.SelectedIndex = index;
        if (CardsList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item)
            return "FAIL 未取到卡片容器";
        if (item.DataContext is not Card card) return "FAIL 容器数据不是 Card";
        _ctxCard = card;
        CardMenuFav.Header = card.Favorite ? "取消收藏" : "收藏";
        BuildMoveMenu(card);
        CardMenu.PlacementTarget = item;
        CardMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        CardMenu.HorizontalOffset = 6;
        CardMenu.IsOpen = true;
        if (openMoveSubmenu && CardMenuMove.HasItems) CardMenuMove.IsSubmenuOpen = true;
        var headers = string.Join(" | ", CardMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()));
        var moves = string.Join(" | ", CardMenuMove.Items.OfType<MenuItem>()
            .Select(m => (m.Header?.ToString() ?? "").Trim()));
        return $"OK 卡片=「{card.Title}」分类={(card.CategoryPath.Length == 0 ? "未分类" : card.CategoryPath)} 菜单项=[{headers}] 移动选项=[{moves}]";
    }

    /// <summary>诊断用：把已打开的卡片菜单（主菜单 + 「移动到分类」弹出层）离屏渲染成 PNG，不依赖屏幕抓图</summary>
    internal string DemoCaptureMenu(string mainPath, string movePath)
    {
        var main = CaptureElement(CardMenu, mainPath);
        var popup = CardMenuMove.Template?.FindName("PART_Popup", CardMenuMove)
                    as System.Windows.Controls.Primitives.Popup;
        var move = popup?.Child is FrameworkElement child && CaptureElement(child, movePath);
        return $"主菜单截图={main} 移动层截图={move} 弹出层={(popup?.Child == null ? "无" : "有")}";
    }

    private static bool CaptureElement(FrameworkElement element, string path)
    {
        try
        {
            element.UpdateLayout();
            var w = (int)Math.Ceiling(element.ActualWidth);
            var h = (int)Math.Ceiling(element.ActualHeight);
            if (w <= 0 || h <= 0) return false;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(element);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var stream = System.IO.File.Create(path);
            encoder.Save(stream);
            return true;
        }
        catch (Exception ex)
        {
            App.Log("菜单截图失败: " + ex);
            return false;
        }
    }

    /// <summary>诊断用：关闭卡片右键菜单</summary>
    internal void DemoCloseCardMenu()
    {
        if (CardMenuMove.IsSubmenuOpen) CardMenuMove.IsSubmenuOpen = false;
        CardMenu.IsOpen = false;
    }

    /// <summary>诊断用：清空搜索框与筛选，回到「全部卡片」列表（宣传截图用）</summary>
    internal void DemoResetList()
    {
        SearchBox.Text = "";
        _typeFilter = "";
        RefreshChipVisual();
        _filterActive = false;
        _filterDepth = 0;
        RefreshAll();
    }

    /// <summary>诊断用：按关键词搜索，返回命中数量与首条标题</summary>
    internal string DemoSearch(string query)
    {
        SearchBox.Text = query;
        RefreshAll();
        var first = CardsList.Items.Count > 0 && CardsList.Items[0] is Card c ? c.Title : "无";
        return $"关键词=「{query}」命中={CardsList.Items.Count} 首条={first}";
    }

    /// <summary>诊断用：注入临时剪切板库并切到「剪切板」视图，返回条数</summary>
    internal string DemoClipView(ClipStore store)
    {
        AttachClipStore(store);
        _typeFilter = "clip";
        RefreshChipVisual();
        RefreshCards();
        return $"OK 列表内 {ClipList.Items.Count} 条 / 全库 {store.Stats().Count} 条 / 可见={ClipList.Visibility}";
    }

    /// <summary>自测（v1.2.13）：按真实双击路径触发第 index 张卡片，返回是否触发到</summary>
    internal bool DemoDoubleClickCard(int index = 0)
    {
        if (index < 0 || index >= CardsList.Items.Count) return false;
        CardsList.SelectedIndex = index;
        CardsList.ScrollIntoView(CardsList.Items[index]);
        UpdateLayout();
        if (CardsList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item) return false;
        item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = Control.MouseDoubleClickEvent });
        return true;
    }

    /// <summary>自测（v1.2.13）：按真实双击路径触发第 index 条剪切板记录</summary>
    internal bool DemoDoubleClickClip(int index = 0)
    {
        if (index < 0 || index >= ClipList.Items.Count) return false;
        ClipList.SelectedIndex = index;
        ClipList.ScrollIntoView(ClipList.Items[index]);
        UpdateLayout();
        if (ClipList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item) return false;
        item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = Control.MouseDoubleClickEvent });
        return true;
    }

    /// <summary>自测：当前卡片视图里第 index 张卡（拿标题给测试核对）</summary>
    internal Card? DemoCardAt(int index = 0) =>
        index >= 0 && index < CardsList.Items.Count ? CardsList.Items[index] as Card : null;

    /// <summary>诊断用：回到「全部」卡片视图，核对剪切板列表已隐藏、互不混排</summary>
    internal string DemoMergedView(ClipStore store)
    {
        _typeFilter = "";
        RefreshChipVisual();
        RefreshCards();
        return $"OK 卡片 {CardsList.Items.Count} / 剪切板 {ClipList.Items.Count} / 剪切板可见={ClipList.Visibility}";
    }

    /// <summary>诊断用：切到指定类型筛选（""/rich/text/fav），返回命中数量与类型标签明细</summary>
    internal string DemoTypeFilter(string tag)
    {
        SearchBox.Text = "";
        _typeFilter = tag;
        _filterActive = false;
        RefreshChipVisual();
        RefreshCards();
        var list = CardsList.Items.Cast<Card>().ToList();
        var labels = string.Join("、", list.Take(6).Select(c => $"#{c.Id}:{c.TypeLabel}"));
        return $"筛选={tag} 命中={list.Count}｜{labels}";
    }

    /// <summary>诊断用：把界面弄成"有搜索词 + 有分类筛选"的状态，复现新建后看不见的问题</summary>
    internal string DemoDirtyFilters()
    {
        _typeFilter = "";
        _filterActive = true;
        _f1 = "示例"; _f2 = ""; _f3 = "";
        _filterDepth = 1;
        SearchBox.Text = "zzzz不匹配";
        RefreshChipVisual();
        RefreshCards();
        return $"OK 卡片 {CardsList.Items.Count} / 筛选=示例 / 关键词=zzzz不匹配";
    }

    /// <summary>诊断用：当前列表里是否能看到这张卡（自测用）</summary>
    internal string DemoCheckCard(long id)
    {
        var list = CardsList.Items.Cast<Card>().ToList();
        var idx = list.FindIndex(c => c.Id == id);
        return $"卡片 {list.Count} 张 / 目标 id={id} 位置={idx} / 选中={CardsList.SelectedIndex} / 关键词=「{SearchBox.Text}」";
    }

    /// <summary>
    /// 自测用：模拟点第 index 张卡的星标，返回星标字形、颜色、库里写的值和实例是否被换掉。
    /// 用来抓「点了星标有的变色有的不变」和「收藏后点标签页卡一下」这两个问题。
    /// </summary>
    internal string DemoStarClick(int index = 0)
    {
        if (index < 0 || index >= _cardView.Count) return "no-card";
        var card = _cardView[index];
        var container = CardsList.ItemContainerGenerator.ContainerFromIndex(index) as DependencyObject;
        ToggleFavoriteCard(card);
        CardsList.UpdateLayout();
        var tb = container == null ? null : FindChild<TextBlock>(container, "StarIco");
        var glyph = tb?.Text == "\uE735" ? "solid" : tb?.Text == "\uE734" ? "hollow" : "unknown";
        var fg = (tb?.Foreground as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "null";
        var same = ReferenceEquals(_store.Cards.FirstOrDefault(x => x.Id == card.Id), card);
        return $"fav={card.Favorite} glyph={glyph} fg={fg} sameInstance={same} db={_store.FavoriteInDb(card.Id)}";
    }

    /// <summary>自测用：当前列表项数与分页位置，用来确认收藏后列表没被重置</summary>
    internal string DemoListState()
        => $"items={CardsList.Items.Count} shown={_shownCards} start={_winStart} total={_cardResult.Count}";

    /// <summary>诊断用：打开第一个分类节点的右键菜单，返回菜单状态文本</summary>
    internal string DemoOpenCategoryMenu()
    {
        if (CatTree.ItemContainerGenerator.ContainerFromIndex(0) is not TreeViewItem tvi)
            return "FAIL 未找到分类节点容器";
        if (tvi.DataContext is not CatNode n) return "FAIL 节点无 CatNode 数据";
        tvi.IsSelected = true;
        _ctxNode = n;
        var uncategorized = string.IsNullOrWhiteSpace(n.C1) && n.Level == 1;
        CatMenuRename.IsEnabled = !uncategorized;
        CatMenuClear.IsEnabled = !uncategorized;
        CatTree.ContextMenu.PlacementTarget = tvi;
        CatTree.ContextMenu.IsOpen = true;
        return $"OK 节点=「{n.Name}」级别={n.Level} 重命名可用={CatMenuRename.IsEnabled} 清除可用={CatMenuClear.IsEnabled} 菜单已打开={CatTree.ContextMenu.IsOpen}";
    }

    private void CatNewCard_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxNode is not { } n) return;
        var draft = new Card { Cat1 = n.C1, Cat2 = n.C2, Cat3 = n.C3 };
        // 三级节点直接在自身下建卡；一级/二级节点把光标所在层作为上级，其余留空
        if (n.Level == 1) { draft.Cat2 = ""; draft.Cat3 = ""; }
        if (n.Level == 2) { draft.Cat3 = ""; }
        Hide();
        Host.OpenEditor(draft);
    }

    private void CatRename_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxNode is not { } n) return;
        var input = InputDialog.Show(this, "重命名分类", $"把「{n.Name}」改成：", n.Name);
        if (input == null) return;
        input = input.Trim();
        if (input.Length == 0 || input == n.Name) return;
        var affected = _store.RenameCategory(n.C1, n.C2, n.C3, n.Level, input);
        RefreshAll();
        ShowToast($"已重命名，{affected} 张卡片同步更新");
    }

    private void CatClear_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxNode is not { } n) return;
        var msg = $"清除分类「{n.Name}」？\n该分类下的卡片不会被删除，会移到上一级（一级分类则回到「未分类」）。";
        if (MessageBox.Show(this, msg, "清除分类", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        _store.CreateBackup();
        var affected = _store.ClearCategory(n.C1, n.C2, n.C3, n.Level);
        RefreshAll();
        ShowToast($"已清除分类，{affected} 张卡片移入上级");
    }

    private void RebuildTree()
    {
        _treeRebuilding = true;
        try
        {
            var roots = new List<CatNode>();
            foreach (var g1 in _store.Cards.GroupBy(c => c.Cat1).OrderBy(g => g.Key))
            {
                var n1 = new CatNode
                {
                    Name = string.IsNullOrWhiteSpace(g1.Key) ? "未分类" : g1.Key,
                    C1 = g1.Key, Level = 1, Count = g1.Count()
                };
                foreach (var g2 in g1.Where(c => !string.IsNullOrWhiteSpace(c.Cat2))
                             .GroupBy(c => c.Cat2).OrderBy(g => g.Key))
                {
                    var n2 = new CatNode
                    {
                        Name = g2.Key, C1 = g1.Key, C2 = g2.Key, Level = 2, Count = g2.Count()
                    };
                    foreach (var g3 in g2.Where(c => !string.IsNullOrWhiteSpace(c.Cat3))
                                 .GroupBy(c => c.Cat3).OrderBy(g => g.Key))
                    {
                        n2.Children.Add(new CatNode
                        {
                            Name = g3.Key, C1 = g1.Key, C2 = g2.Key, C3 = g3.Key,
                            Level = 3, Count = g3.Count()
                        });
                    }
                    n1.Children.Add(n2);
                }
                roots.Add(n1);
            }
            CatTree.ItemsSource = roots;
        }
        finally { _treeRebuilding = false; }
        RestoreTreeSelection();
    }

    /// <summary>
    /// 树重建后把选中项找回来：分类筛选还在生效时，左侧必须能看到选中在哪一级；
    /// 目标分类已经不存在（改名/删除/清空）就顺手取消筛选，避免"列表被过滤但看不出来"。
    /// </summary>
    private void RestoreTreeSelection()
    {
        if (!_filterActive) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _treeRebuilding = true;
            try
            {
                ItemsControl parent = CatTree;
                TreeViewItem? find = null;
                IEnumerable<CatNode>? level = CatTree.ItemsSource as IEnumerable<CatNode>;
                for (var lv = 1; lv <= _filterDepth && level != null; lv++)
                {
                    var node = level.FirstOrDefault(x => x.Level == lv
                        && (lv == 1 ? x.C1 == _f1 : lv == 2 ? x.C2 == _f2 : x.C3 == _f3));
                    if (node == null) break;
                    parent.UpdateLayout();
                    if (parent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem tvi) break;
                    if (lv == _filterDepth) { find = tvi; break; }
                    tvi.IsExpanded = true;
                    tvi.UpdateLayout();
                    parent = tvi;
                    level = node.Children;
                }
                if (find != null) find.IsSelected = true;
                else
                {
                    // 筛选目标已不存在：清掉筛选，让列表和左侧导航保持一致
                    _filterActive = false;
                    _filterDepth = 0;
                    _f1 = _f2 = _f3 = "";
                    RefreshCards();
                }
            }
            finally { _treeRebuilding = false; }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// 新建卡片保存后调用：清掉搜索词与类型/分类筛选，确保新卡片一定出现在列表里并选中它。
    /// （之前新建后看不到、必须重启软件，就是因为保存后树的选中丢了、分类筛选还留着，把新卡过滤掉了）
    /// </summary>
    internal void RevealNewCard(long id)
    {
        _typeFilter = "";
        _filterActive = false;
        _filterDepth = 0;
        _f1 = _f2 = _f3 = "";
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
        RefreshChipVisual();
        _store.Reload();
        RefreshAll();
        // 目标卡可能落在被回收的窗口之外：把窗口挪到它附近，再看它在不在列表里
        var idx = _cardResult.FindIndex(c => c.Id == id);
        if (idx >= 0)
        {
            _shownCards = Math.Min(_cardResult.Count, Math.Max(_shownCards, idx + 1));
            _winStart = Math.Max(0, Math.Min(idx, _shownCards - _winCap));
            if (idx - _winStart >= _winCap) _winStart = idx;
            SyncCardView();
            CardsList.UpdateLayout();
        }
        var vi = idx - _winStart;
        if (idx >= 0 && vi >= 0 && vi < _cardView.Count)
        {
            CardsList.SelectedIndex = vi;
            CardsList.ScrollIntoView(CardsList.Items[vi]);
            ShowToast($"已保存并定位到：{_cardView[vi].Title}");
        }
        else ShowToast("已保存，但当前列表里没找到这张卡片");
    }

    private void RefreshCards()
    {
        _searchDebounce.Stop();
        StopHover();
        var clipMode = _typeFilter == "clip";
        // 卡片与剪切板是两个视图：切换标签页就切换搜索范围，互不混排
        var showCards = !clipMode;
        var showClips = clipMode;

        _cardResult = showCards
            ? _store.Search(SearchBox.Text).Where(MatchFilter).Where(MatchType).ToList()
            : new List<Card>();
        _winStart = 0;
        _shownCards = Math.Min(_pageSize, _cardResult.Count);
        SyncCardView();
        var cards = _cardResult;
        CardsList.Visibility = showCards && cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var clips = showClips
            ? _clipStore?.Query(SearchBox.Text, 300) ?? new List<ClipItem>()
            : new List<ClipItem>();
        ClipList.ItemsSource = clips;
        ClipList.Visibility = showClips && clips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipSectionHead.Visibility = ClipList.Visibility;
        ClipSectionCount.Text = ClipList.Visibility == Visibility.Visible ? $"{clips.Count} 条" : "";
        ReorderListBlocks(clipsFirst: clipMode);
        EmptyHint.Text = clipMode
            ? "剪切板里没有匹配的内容 · 换个关键词，或复制点东西再回来"
            : "没有匹配的卡片 · 换个关键词，或点「全部」看全部卡片";
        EmptyHint.Visibility = CardsList.Visibility == Visibility.Collapsed && ClipList.Visibility == Visibility.Collapsed
            ? Visibility.Visible
            : Visibility.Collapsed;

        SearchHint.Text = clipMode ? "搜索剪切板内容…" : "搜索卡片内容…";
        HintRight.Text = clipMode ? "双击复制并粘贴 · ↑↓ 选择" : "双击复制 · ↑↓ 选择 · Esc 关闭 · Alt+S 呼出";
        HintRight.ToolTip = "卡片与剪切板分开视图、分开存储、分开清理";
        if (!clipMode) AllBtn.IsChecked = !_filterActive;   // 导航选中态跟着分类筛选走

        if (cards.Count > 0) CardsList.SelectedIndex = 0;
        else if (clips.Count > 0) ClipList.SelectedIndex = 0;
        UpdateCountStatus();
        if (cards.Count > _shownCards) TopUpIfShort();
    }

    /// <summary>
    /// 列表顺序：剪切板视图时把剪切板分区提到最前（卡片本来就隐藏），卡片视图时卡片在上。
    /// </summary>
    private void ReorderListBlocks(bool clipsFirst)
    {
        var order = clipsFirst
            ? new FrameworkElement[] { ClipSectionHead, ClipList, CardsList }
            : new FrameworkElement[] { CardsList, ClipSectionHead, ClipList };
        for (var i = 0; i < order.Length; i++)
        {
            var el = order[i];
            if (!ReferenceEquals(el.Parent, ListStack)) continue;
            var idx = ListStack.Children.IndexOf(el);
            if (idx == i) continue;
            ListStack.Children.Remove(el);
            ListStack.Children.Insert(i, el);
        }
    }

    /// <summary>两个列表只允许有一个选中项，避免出现两处高亮</summary>
    private void CardsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CardsList.SelectedIndex >= 0 && ClipList.SelectedIndex >= 0) ClipList.SelectedIndex = -1;
    }

    private void ClipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClipList.SelectedIndex >= 0 && CardsList.SelectedIndex >= 0) CardsList.SelectedIndex = -1;
    }

    /// <summary>全量刷新：分类树 + 卡片（面板呼出、编辑器保存后调用）</summary>
    public void RefreshAll()
    {
        RebuildTree();
        RefreshCards();
    }

    /// <summary>编辑器保存/删除后由主窗口回调，锁定时也能立即看到新内容</summary>
    public void RefreshFromHost() => RefreshAll();

    private void UpdateCountStatus()
    {
        AllCount.Text = _store.Cards.Count.ToString();
        var clipTotal = _clipStore?.Stats().Count ?? 0;
        if (_typeFilter == "clip")
        {
            StatusText.Text = $"剪切板 {ClipList.Items.Count} 条 · 共 {clipTotal} 条";
            return;
        }
        var total = _cardResult.Count;
        var paged = _shownCards < total
            ? (_winStart > 0
                ? $"（已加载 {_winStart + 1}–{_shownCards} / {total}，继续下滑）"
                : $"（已显示 {_shownCards}，下滑继续加载）")
            : "";
        var cardPart = _filterActive
            ? $"分类内 {total} 张 · 全部 {_store.Cards.Count} 张{paged}"
            : $"共 {_store.Cards.Count} 张卡片{(total < _store.Cards.Count ? $" · 命中 {total} 张{paged}" : paged)}";
        StatusText.Text = ClipList.Visibility == Visibility.Visible
            ? $"{cardPart} · 剪切板 {ClipList.Items.Count} 条（共 {clipTotal} 条）"
            : cardPart;
    }

    private void ShowToast(string message)
    {
        StatusText.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private async void CopyCard(Card card)
    {
        ShowToast("复制中…");
        var ok = await ClipboardService.RunAsync(() => ClipboardService.CopyCard(card));
        ShowToast(ok ? $"✓ 已复制：{card.Title}" : "复制失败：系统剪贴板异常，请稍后再试");
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
                HideSearch();
                e.Handled = true;
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
            case Key.B when Keyboard.Modifiers == ModifierKeys.Control:
                ApplyNavCollapsed(!_navCollapsed);
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        // 卡片在前、剪切板在后，合成一条选择序列；只有可见的列表参与
        var seq = new List<(ListBox list, int index)>();
        if (CardsList.Visibility == Visibility.Visible)
            for (var i = 0; i < CardsList.Items.Count; i++) seq.Add((CardsList, i));
        if (ClipList.Visibility == Visibility.Visible)
            for (var i = 0; i < ClipList.Items.Count; i++) seq.Add((ClipList, i));
        if (seq.Count == 0) return;

        var pos = seq.FindIndex(s => s.list.SelectedIndex == s.index);
        var next = pos < 0 ? 0 : Math.Clamp(pos + delta, 0, seq.Count - 1);
        var (list, index) = seq[next];
        var other = ReferenceEquals(list, CardsList) ? ClipList : CardsList;
        other.SelectedIndex = -1;
        list.SelectedIndex = index;
        if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement el)
            el.BringIntoView();
    }

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card c) ToggleFavoriteCard(c);
    }

    /// <summary>
    /// 收藏切换：只写 favorite 一列，卡片对象本身不变，星标靠属性通知即时换色。
    /// 以前这里走 Save()→Reload()，整库重读一遍还换掉所有卡片实例：
    /// 容器复用的卡片星标不变色，下一次刷新又要重建全部搜索缓存，点标签页就卡一下。
    /// </summary>
    private void ToggleFavoriteCard(Card card)
    {
        var fav = !card.Favorite;
        _store.SetFavorite(card, fav);
        ShowToast(fav ? "已收藏" : "已取消收藏");
        // 只有「收藏」筛选的列表内容会因此变化；其余视图原地不动，避免跳回第一页
        if (_typeFilter == "fav") RefreshCards();
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card c) CopyCard(c);
    }

    private async void ImgBtn_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card { HasImage: true } c)
        {
            ShowToast("复制中…");
            var ok = await ClipboardService.RunAsync(() => ClipboardService.CopyImage(c.FirstImageSrc));
            ShowToast(ok ? "✓ 已复制图片" : "复制失败：系统剪贴板异常，请稍后再试");
        }
    }

    /// <summary>呼出面板前的前台窗口句柄</summary>
    internal IntPtr LastForegroundHwnd;

    private void SegBtn_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card c) PasteCard(c);
    }

    /// <summary>自动粘贴一张富文本卡片（列表「粘贴」按钮与阅览框共用）</summary>
    private async void PasteCard(Card card)
    {
        if (string.IsNullOrWhiteSpace(card.RichXaml))
        {
            ShowToast("该卡非富文本，直接复制即可");
            return;
        }
        PasteQueue.Start(card);
        if (!PasteQueue.Active)
        {
            ShowToast("未解析出可分段内容");
            return;
        }
        var target = ForegroundTracker.LastExternalHwnd != IntPtr.Zero
            ? ForegroundTracker.LastExternalHwnd
            : LastForegroundHwnd;
        Hide();
        await PasteQueue.AutoRunAsync(target);
        if (_pinned) ShowAtCursor();
        else Host.ShowBalloon();
    }

    private void EditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Card c)
            Host.OpenEditor(c);
    }

    private void Card_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CardsList.SelectedItem is not Card c) return;
        if (_readMode)
        {
            OpenCardReader(c);
            return;
        }
        CopyCard(c);
    }

    /// <summary>阅读模式：双击卡片打开只读阅览框，底部保留复制 / 粘贴 / 编辑</summary>
    private void OpenCardReader(Card card)
    {
        ReadViewerWindow.ShowCard(this, card,
            copy: () => ClipboardService.RunAsync(() => ClipboardService.CopyCard(card)),
            paste: card.IsRich ? w => { w.Close(); PasteCard(card); } : null,
            edit: w => { w.Close(); Host.OpenEditor(card); });
    }

    // ---------- 卡片右键菜单 ----------

    private Card? _ctxCard;

    private void CardsList_ContextOpening(object sender, ContextMenuEventArgs e)
    {
        _ctxCard = null;
        if (e.OriginalSource is DependencyObject src)
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is ListBoxItem { DataContext: Card card } item)
                {
                    _ctxCard = card;
                    item.IsSelected = true;
                    break;
                }
                if (d is ListBox) break;
            }
        }
        StopHover();
        if (_ctxCard == null)
        {
            e.Handled = true;
            return;
        }
        CardMenuFav.Header = _ctxCard.Favorite ? "取消收藏" : "收藏";
        BuildMoveMenu(_ctxCard);
    }

    /// <summary>
    /// 「移动到分类」菜单：只列这张卡实际用到的层级。
    /// 卡片只有一级就只出一级选项，有二级才带二级，有三级才带三级；每一层都可直接点击，不强制往下钻。
    /// </summary>
    private void BuildMoveMenu(Card card)
    {
        CardMenuMove.Items.Clear();

        var depth = !string.IsNullOrWhiteSpace(card.Cat3) ? 3
            : !string.IsNullOrWhiteSpace(card.Cat2) ? 2 : 1;

        var none = new MenuItem { Header = CurrentMark(card, "", "", "") + "未分类" };
        none.IsEnabled = !string.IsNullOrWhiteSpace(card.Cat1);
        none.Click += (_, _) => MoveCardTo(card, "", "", "");
        CardMenuMove.Items.Add(none);
        CardMenuMove.Items.Add(new Separator());

        void AddItem(string c1, string c2, string c3, string text, bool nested)
        {
            var item = new MenuItem
            {
                Header = CurrentMark(card, c1, c2, c3) + (nested ? "　└ " : "") + text
            };
            item.Click += (_, _) => MoveCardTo(card, c1, c2, c3);
            CardMenuMove.Items.Add(item);
        }

        foreach (var g1 in _store.Cards.Where(c => !string.IsNullOrWhiteSpace(c.Cat1))
                     .GroupBy(c => c.Cat1).OrderBy(g => g.Key))
        {
            var c1 = g1.Key;
            AddItem(c1, "", "", c1, false);
            if (depth < 2) continue;

            foreach (var g2 in g1.Where(c => !string.IsNullOrWhiteSpace(c.Cat2))
                         .GroupBy(c => c.Cat2).OrderBy(g => g.Key))
            {
                var c2 = g2.Key;
                AddItem(c1, c2, "", c2, true);
                if (depth < 3) continue;

                foreach (var g3 in g2.Where(c => !string.IsNullOrWhiteSpace(c.Cat3))
                             .GroupBy(c => c.Cat3).OrderBy(g => g.Key))
                {
                    AddItem(c1, c2, g3.Key, g3.Key, true);
                }
            }
        }
    }

    private static string CurrentMark(Card card, string c1, string c2, string c3) =>
        card.Cat1 == c1 && card.Cat2 == c2 && card.Cat3 == c3 ? "✓ " : "";

    private void MoveCardTo(Card card, string c1, string c2, string c3)
    {
        if (card.Cat1 == c1 && card.Cat2 == c2 && card.Cat3 == c3)
        {
            ShowToast("已在该分类下");
            return;
        }
        if (card.Id <= 0) return;
        _store.MoveCategory(card, c1, c2, c3);
        RefreshAll();
        var path = string.Join(" / ", new[] { c1, c2, c3 }.Where(s => !string.IsNullOrWhiteSpace(s)));
        ShowToast($"已移动到：{(path.Length == 0 ? "未分类" : path)}");
    }

    private void CardMenuEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxCard == null) return;
        var card = _ctxCard;
        if (!_pinned) Hide();
        Host.OpenEditor(card);
    }

    private void CardMenuFav_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxCard == null) return;
        ToggleFavoriteCard(_ctxCard);
    }

    private void CardMenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxCard == null) return;
        var card = _ctxCard;
        var title = string.IsNullOrWhiteSpace(card.Title) ? "未命名卡片" : card.Title;
        var result = MessageBox.Show(this,
            $"删除卡片「{title}」？\n\n删除后不可恢复。",
            "删除卡片", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        if (result != MessageBoxResult.OK) return;
        _store.Delete(card.Id);
        _ctxCard = null;
        RefreshAll();
        ShowToast($"已删除：{title}");
    }

    // ---------- 剪切板历史：列表操作 ----------

    private void ClipItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipItem item) return;
        if (_readMode)
        {
            OpenClipReader(item);
            return;
        }
        _ = CopyClipItemAsync(item, paste: true);
    }

    /// <summary>阅读模式：双击剪切板记录打开只读阅览框（图片按窗口缩放，富文本还原排版）</summary>
    private void OpenClipReader(ClipItem item)
    {
        ReadViewerWindow.ShowClip(this, item,
            copy: async () =>
            {
                ClipWatcher.NoteInternalWrite(); // 自己写剪贴板，别再记一条历史
                var ok = await ClipboardService.RunAsync(() => ClipboardService.CopyClip(item, false));
                if (ok) _clipStore?.Touch(item.Id);
                return ok;
            },
            paste: w => { w.Close(); _ = CopyClipItemAsync(item, paste: true); });
    }

    private void ClipCopy_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ClipItem item) _ = CopyClipItemAsync(item, paste: false);
    }

    private async void ClipPaste_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not ClipItem item) return;
        // Shift 按住时只贴纯文本（去掉格式）
        var plain = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        await CopyClipItemAsync(item, paste: true, plainOnly: plain);
    }

    /// <summary>复制一条历史；paste=true 时接着切回聊天窗口自动 Ctrl+V</summary>
    private async Task CopyClipItemAsync(ClipItem item, bool paste, bool plainOnly = false)
    {
        ShowToast(paste ? "粘贴中…" : "复制中…");
        ClipWatcher.NoteInternalWrite(); // 自己写剪贴板，别再记一条历史
        var ok = await ClipboardService.RunAsync(() => ClipboardService.CopyClip(item, plainOnly));
        if (!ok)
        {
            ShowToast("复制失败：系统剪贴板异常，请稍后再试");
            return;
        }
        _clipStore?.Touch(item.Id);
        if (!paste)
        {
            ShowToast($"✓ 已复制：{item.Summary}");
            return;
        }
        var target = ForegroundTracker.LastExternalHwnd != IntPtr.Zero
            ? ForegroundTracker.LastExternalHwnd
            : LastForegroundHwnd;
        Hide(); // 让出焦点给聊天窗口，不弹悬浮球
        var done = await PasteQueue.PasteOnceAsync(target);
        if (_pinned) ShowAtCursor();
        else Host.ShowBalloon();
        if (_pinned) ShowToast(done ? "✓ 已粘贴" : "目标窗口未激活，请手动 Ctrl+V");
    }

    private void ClipList_ContextOpening(object sender, ContextMenuEventArgs e)
    {
        _ctxClip = null;
        if (e.OriginalSource is DependencyObject src)
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is ListBoxItem { DataContext: ClipItem item } cItem)
                {
                    _ctxClip = item;
                    cItem.IsSelected = true;
                    break;
                }
                if (d is ListBox) break;
            }
        }
        if (_ctxClip == null)
        {
            e.Handled = true;
            return;
        }
        ClipMenuPin.Header = _ctxClip.Pinned ? "取消置顶" : "置顶";
    }

    private void ClipMenuCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxClip != null) _ = CopyClipItemAsync(_ctxClip, paste: false);
    }

    private void ClipMenuPaste_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxClip != null) _ = CopyClipItemAsync(_ctxClip, paste: true);
    }

    private void ClipMenuPin_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxClip == null || _clipStore == null) return;
        _clipStore.TogglePin(_ctxClip.Id);
        ShowToast(_ctxClip.Pinned ? "已取消置顶" : "已置顶");
        RefreshCards();
    }

    private void ClipMenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxClip == null || _clipStore == null) return;
        var summary = _ctxClip.Summary;
        var result = MessageBox.Show(this,
            $"从剪切板历史中删除这条记录？\n\n「{summary}」\n\n删除后不可恢复。",
            "删除记录", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (result != MessageBoxResult.OK) return;
        _clipStore.Delete(_ctxClip.Id);
        _ctxClip = null;
        RefreshCards();
        ShowToast("已删除该条记录");
    }

    private void ClipMenuClear_Click(object sender, RoutedEventArgs e)
    {
        if (_clipStore == null) return;
        var result = MessageBox.Show(this,
            "清空剪切板历史？\n\n置顶的记录会保留，其余全部删除，不可恢复。",
            "清空剪切板历史", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (result != MessageBoxResult.OK) return;
        var removed = _clipStore.Clear(keepPinned: true);
        RefreshCards();
        ShowToast($"已清空 {removed} 条记录");
    }
}

/// <summary>分类树节点：Level 1/2/3，空分类名归入「未分类」</summary>
public sealed class CatNode
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public int Level { get; set; }
    public string C1 { get; set; } = "";
    public string C2 { get; set; } = "";
    public string C3 { get; set; } = "";
    public List<CatNode> Children { get; set; } = new();
}


