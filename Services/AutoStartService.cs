using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ChatSnippet.Services;

/// <summary>开机自启：写 HKCU 的 Run 项，指向当前正在运行的 exe。</summary>
public static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ChatSnippet";

    /// <summary>当前进程的可执行文件完整路径</summary>
    public static string ExecutablePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";

    /// <summary>注册表里已存在的启动命令（没有则为 null）</summary>
    public static string? CurrentCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsEnabled => !string.IsNullOrWhiteSpace(CurrentCommand());

    /// <summary>启动项是否指向当前这个 exe（用户挪动过文件后可能不一致）</summary>
    public static bool PointsToCurrent
    {
        get
        {
            var cmd = CurrentCommand();
            if (string.IsNullOrWhiteSpace(cmd)) return false;
            var target = TrimQuotes(cmd.Trim()).Split('"')[0].Trim();
            return string.Equals(
                Path.GetFullPath(target).TrimEnd('\\'),
                Path.GetFullPath(ExecutablePath).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>开启或关闭自启，返回是否成功；失败原因通过 error 返回</summary>
    public static bool SetEnabled(bool enabled, out string error)
    {
        error = "";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                var exe = ExecutablePath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    error = "取不到当前程序路径，无法写入启动项。";
                    return false;
                }
                key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string TrimQuotes(string s) =>
        s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;
}
