using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ChatSnippet.Views;

/// <summary>
/// 迷你悬浮球：面板关闭后的驻留入口。
/// 双击重新打开搜索面板，按住可拖动位置（位置记忆），不抢焦点。
/// </summary>
public sealed class BalloonWindow : Window
{
    private readonly MainWindow _host;

    private static string PosPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "balloon.txt");

    public BalloonWindow(MainWindow host)
    {
        _host = host;
        Width = 48;
        Height = 48;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;

        var circle = new Border
        {
            CornerRadius = new CornerRadius(24),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.4 },
            ToolTip = $"双击打开{App.DisplayName}（Alt+S）\n按住可拖动位置",
            Cursor = Cursors.Hand
        };
        // v1.2.20：悬浮球颜色跟随「设置-通用-外观」的强调色主题，切主题即时变色
        circle.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        circle.MouseEnter += (_, _) => circle.SetResourceReference(Border.BackgroundProperty, "AccentHoverBrush");
        circle.MouseLeave += (_, _) => circle.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        circle.Child = new TextBlock
        {
            Text = "速",
            Foreground = Brushes.White,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Content = circle;

        MouseLeftButtonDown += OnDown;
        SourceInitialized += (_, _) =>
        {
            // WS_EX_NOACTIVATE：点击悬浮球不夺走聊天窗口焦点
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, -20);
            SetWindowLong(hwnd, -20, ex | 0x08000000);
            PushToTop();
            // v1.2.9：WPF 的 Topmost 会被后出现的置顶窗口（全屏播放器、其它悬浮工具、
            // 资源管理器重启等）盖住，定时把窗口重新压回置顶带最上层
            _topTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromSeconds(1.2), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => PushToTop(), Dispatcher);
            _topTimer.Start();
        };
        Closed += (_, _) => { _topTimer?.Stop(); _topTimer = null; };
    }

    private System.Windows.Threading.DispatcherTimer? _topTimer;

    private const int HwndTopmost = -1;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>把悬浮球重新置顶（不改位置、不抢焦点）</summary>
    private void PushToTop()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            Topmost = true;
            SetWindowPos(hwnd, new IntPtr(HwndTopmost), 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
        }
        catch { /* 窗口已销毁时忽略 */ }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public void ShowAtLastPosition()
    {
        // 默认仍在主屏右下角；存档位置则按整个虚拟桌面校验，覆盖主屏左右、上方的副屏。
        // 只用主屏 WorkArea 会把合法的副屏坐标误判为越界，重开面板后球就被拉回主屏。
        var primary = SystemParameters.WorkArea; // DIP
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        double x = primary.Right - Width - 28, y = primary.Bottom - Height - 180;
        try
        {
            if (File.Exists(PosPath))
            {
                var parts = File.ReadAllText(PosPath).Split(',');
                x = double.Parse(parts[0]);
                y = double.Parse(parts[1]);
                // 真正拖到所有显示器之外才回主屏，副屏位置原样恢复
                if (!PositionUsable(x, y, desktop))
                { x = primary.Right - Width - 28; y = primary.Bottom - Height - 180; }
            }
        }
        catch { /* 位置文件损坏时用默认位置 */ }
        Left = x;
        Top = y;
        Show();
    }

    private static bool PositionUsable(double x, double y, Rect virtualDesktop) =>
        x >= virtualDesktop.Left - 20 && x <= virtualDesktop.Right - 20 &&
        y >= virtualDesktop.Top - 20 && y <= virtualDesktop.Bottom - 20;

    internal static bool PositionUsableForTest(double x, double y, Rect virtualDesktop) =>
        PositionUsable(x, y, virtualDesktop);

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _host.OpenPanelFromBalloon();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); SavePos(); }
            catch { /* 非拖动状态忽略 */ }
        }
    }

    private void SavePos()
    {
        try { File.WriteAllText(PosPath, $"{Left},{Top}"); }
        catch { /* 位置保存失败不影响使用 */ }
    }
}
