using System.Runtime.InteropServices;
using System.Text;

namespace ChatSnippet.Services;

/// <summary>
/// 监听系统前台窗口变化，记录最近一个非本进程窗口。
/// 自动粘贴的真实目标：用户点过聊天消息框后再点「自动」，也能拿到正确的消息框窗口。
/// </summary>
public static class ForegroundTracker
{
    private static IntPtr _hook;
    private static WinEventProc? _proc; // 防止委托被 GC

    public static IntPtr LastExternalHwnd { get; private set; }
    public static string LastExternalTitle { get; private set; } = "";

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);

    public static void Install()
    {
        _proc = Callback;
        // EVENT_SYSTEM_FOREGROUND=3，WINEVENT_OUTOFCONTEXT=0：不需要注入目标进程
        _hook = SetWinEventHook(3, 3, IntPtr.Zero, _proc, 0, 0, 0);
        App.Log($"前台窗口跟踪已安装 hook={_hook}");
    }

    private static void Callback(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)Environment.ProcessId) return; // 自己的面板/提示窗/悬浮球不算目标
            var sb = new StringBuilder(256);
            GetWindowTextW(hwnd, sb, 256);
            LastExternalHwnd = hwnd;
            LastExternalTitle = sb.ToString();
        }
        catch { /* 系统回调必须静默 */ }
    }
}
