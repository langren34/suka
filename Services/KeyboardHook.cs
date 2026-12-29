using System.Runtime.InteropServices;
using System.Windows;

namespace ChatSnippet.Services;

/// <summary>
/// 全局低级键盘钩子：仅在分段粘贴队列激活时监听 Ctrl+V（推进下一段）与 Esc（结束）。
/// 只监听、不吞键，不影响系统正常复制粘贴。
/// </summary>
public static class KeyboardHook
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const uint VK_V = 0x56;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_CONTROL = 0x11;

    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int ptX; public int ptY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode; public uint scanCode; public uint flags; public uint time; public UIntPtr dwExtraInfo; }

    private static IntPtr _hook;
    private static LowLevelProc? _proc; // 防止委托被 GC

    public static void Install()
    {
        var t = new Thread(() =>
        {
            _proc = Callback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
            App.Log(_hook == IntPtr.Zero
                ? $"键盘钩子安装失败 err={Marshal.GetLastWin32Error()}"
                : "键盘钩子已安装");
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        })
        { IsBackground = true, Name = "ChatSnippetKbdHook" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() == WM_KEYDOWN && PasteQueue.Active)
        {
            var vk = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam).vkCode;
            if (vk == VK_V && !PasteQueue.IsAuto && (GetAsyncKeyState((int)VK_CONTROL) & 0x8000) != 0)
            {
                // 目标应用在 keydown 读取剪贴板，延迟后再写入下一段
                Application.Current?.Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(250);
                    PasteQueue.Advance();
                });
            }
            else if (vk == VK_ESCAPE)
            {
                Application.Current?.Dispatcher.BeginInvoke(PasteQueue.Cancel);
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
