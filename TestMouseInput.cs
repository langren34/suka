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

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, nuint extraInfo);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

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

    public static async Task ClickAtOffsetAsync(Visual target, double offsetX, double offsetY)
    {
        var point = target.PointToScreen(new Point(offsetX, offsetY));
        await BringWindowToFrontAsync(target);
        SetCursorPos((int)point.X, (int)point.Y);
        await Task.Delay(40);
        mouse_event(MouseEventLeftDown, 0, 0, 0, 0);
        await Task.Delay(35);
        mouse_event(MouseEventLeftUp, 0, 0, 0, 0);
        await Task.Delay(180);
    }

    public static Task DragFromCenterAsync(Visual target, int deltaX, int deltaY, int steps = 12)
    {
        return DragFromScreenPointAsync(target, CenterScreen(target), deltaX, deltaY, steps);
    }

    public static Task DragFromOffsetAsync(Visual target, double offsetX, double offsetY,
        int deltaX, int deltaY, int steps = 12)
    {
        return DragFromScreenPointAsync(target, target.PointToScreen(new Point(offsetX, offsetY)),
            deltaX, deltaY, steps);
    }

    private static async Task DragFromScreenPointAsync(Visual target, Point start,
        int deltaX, int deltaY, int steps)
    {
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

    public static async Task PressCtrlVAsync(Visual target)
    {
        await BringWindowToFrontAsync(target);
        keybd_event(0x11, 0, 0, 0);
        keybd_event(0x56, 0, 0, 0);
        await Task.Delay(35);
        keybd_event(0x56, 0, 0x0002, 0);
        keybd_event(0x11, 0, 0x0002, 0);
        await Task.Delay(250);
    }

    public static async Task TypeXAsync(Visual target)
    {
        await BringWindowToFrontAsync(target);
        keybd_event(0x58, 0, 0, 0);
        await Task.Delay(35);
        keybd_event(0x58, 0, 0x0002, 0);
        await Task.Delay(180);
    }

    public static bool IsForegroundWindow(Window window)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        return handle != 0 && GetForegroundWindow() == handle;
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
