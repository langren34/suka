using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ChatSnippet.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ChatSnippet.Views;

/// <summary>分段粘贴进度提示小窗：屏幕右下，不抢焦点，队列结束自动隐藏</summary>
public sealed class QueueHintWindow : Window
{
    private readonly TextBlock _title;
    private readonly TextBlock _tip;

    public QueueHintWindow()
    {
        Width = 330;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x45)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 16, 12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 }
        };
        var stack = new StackPanel();
        _title = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        };
        _tip = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC2, 0xE8)),
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        stack.Children.Add(_title);
        stack.Children.Add(_tip);
        border.Child = stack;
        Content = border;

        SourceInitialized += (_, _) =>
        {
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW：显示时不抢焦点、不出现在 Alt+Tab
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, -20);
            SetWindowLong(hwnd, -20, ex | 0x08000000 | 0x00000080);
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public void UpdateState()
    {
        if (!PasteQueue.Active)
        {
            Hide();
            return;
        }
        _title.Text = PasteQueue.IsAuto
            ? $"自动粘贴中 {PasteQueue.Position}/{PasteQueue.Total}"
            : $"分段粘贴 {PasteQueue.Position}/{PasteQueue.Total} 段已就绪";
        var targetTitle = PasteQueue.AutoTargetTitle;
        if (targetTitle.Length > 22) targetTitle = targetTitle[..22] + "…";
        _tip.Text = PasteQueue.IsAuto
            ? (string.IsNullOrWhiteSpace(targetTitle)
                ? "正在逐段粘贴到聊天窗口，请勿切换窗口；Esc 中止"
                : $"正在粘贴到「{targetTitle}」，请勿切换窗口；Esc 中止")
            : "到聊天窗口按 Ctrl+V，每按一次自动切换下一段；Esc 结束";
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 20;
        if (!IsVisible)
        {
            Top = wa.Bottom - 120;
            Show();
        }
        Top = wa.Bottom - ActualHeight - 20;
    }
}
