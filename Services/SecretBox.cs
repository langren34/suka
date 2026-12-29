using System.Security.Cryptography;
using System.Text;

namespace ChatSnippet.Services;

/// <summary>
/// 本机敏感串（App Secret、token）的轻量保护：Windows DPAPI 按当前用户加密，
/// settings.json 里存 "dpapi:" 前缀的密文；换机器或换用户后自动失效（等同未配置）。
/// </summary>
public static class SecretBox
{
    private const string Prefix = "dpapi:";

    public static string Protect(string? plain)
    {
        var text = plain ?? "";
        if (text.Length == 0 || text.StartsWith(Prefix, StringComparison.Ordinal)) return text;
        try
        {
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(bytes);
        }
        catch
        {
            return text; // 加密不可用时退回明文，避免功能直接坏掉
        }
    }

    public static string Unprotect(string? stored)
    {
        var text = stored ?? "";
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return text;
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(text[Prefix.Length..]), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return "";
        }
    }
}
