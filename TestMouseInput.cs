using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace ChatSnippet;

/// <summary>
/// 仅用于发布前自测：通过系统输入队列模拟真实鼠标，避免直接调用事件处理方法而绕过 WPF 路由。
/// </summary>
internal static class TestMouseInput
{
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    public static async Task ClickCenterAsync(Visual target, int holdMs = 35, int afterMs = 140)
    {
        await MoveToCenterAsync(target);
        await Task.Delay(40);
        mouse_event(MouseEventLeftDown, 0, 0, 0, 0);
        await Task.Delay(holdMs);
        mouse_event(MouseEventLeftUp, 0, 0, 0, 0);
        await Task.Delay(afterMs);
    }

    public static async Task DoubleClickCenterAsync(Visual target)
    {
        await ClickCenterAsync(target, 25, 70);
        await ClickCenterAsync(target, 25, 180);
    }

    public static async Task DragFromCenterAsync(Visual target, int deltaX, int deltaY, int steps = 12)
    {
        var start = CenterScreen(target);
        await BringWindowToFrontAsync(target);
        SetCursorPos((int)start.X, (int)start.Y);
        await Task.Delay(60);

        mouse_event(MouseEventLeftDown, 0, 0, 0, 0);
        await Task.Delay(60);
        for (var i = 1; i <= steps; i++)
        {
            SetCursorPos(
                (int)Math.Round(start.X + deltaX * i / (double)steps),
                (int)Math.Round(start.Y + deltaY * i / (double)steps));
            await Task.Delay(18);
        }
        await Task.Delay(60);
        mouse_event(MouseEventLeftUp, 0, 0, 0, 0);
        await Task.Delay(180);
    }

    private static async Task MoveToCenterAsync(Visual target)
    {
        var point = CenterScreen(target);
        await BringWindowToFrontAsync(target);
        SetCursorPos((int)point.X, (int)point.Y);
        await Task.Delay(60);
    }

    private static Point CenterScreen(Visual target)
    {
        var size = target switch
        {
            FrameworkElement element => new Size(element.ActualWidth, element.ActualHeight),
            _ => VisualTreeHelper.GetDescendantBounds(target).Size
        };
        if (size.Width <= 0 || size.Height <= 0)
            size = VisualTreeHelper.GetDescendantBounds(target).Size;
        return target.PointToScreen(new Point(size.Width / 2, size.Height / 2));
    }

    private static async Task BringWindowToFrontAsync(Visual target)
    {
        if (Window.GetWindow(target) is { } window)
        {
            window.Topmost = true;
            window.Activate();
            if (new System.Windows.Interop.WindowInteropHelper(window).Handle is { } handle)
                SetForegroundWindow(handle);
        }
        // 给 WPF 一点时间完成激活、命中测试和输入路由。
        await Task.Delay(40);
    }
}
