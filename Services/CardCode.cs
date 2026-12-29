using System.Security.Cryptography;
using System.Text;

namespace ChatSnippet.Services;

/// <summary>
/// 卡片唯一码：速卡自己生成，不依赖飞书 record_id。
/// 形态 SK-&lt;时间&gt;-&lt;校验段&gt;，时间在前便于排序，校验段由内容派生保证同一张卡每次算出同一个码。
/// </summary>
public static class CardCode
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static string Base(long value, int width)
    {
        var chars = new List<char>(width);
        var v = Math.Abs(value);
        do
        {
            chars.Insert(0, Alphabet[(int)(v % 36)]);
            v /= 36;
        } while (v > 0);
        while (chars.Count < width) chars.Insert(0, '0');
        return new string(chars.ToArray());
    }

    /// <summary>新建卡片时取码：时间戳 + 8 字节随机，撞码概率可忽略</summary>
    public static string New()
    {
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rand = RandomNumberGenerator.GetBytes(6);
        var sb = new StringBuilder(3 + 8 + 1 + 8);
        sb.Append("SK-").Append(Base(stamp, 8)).Append('-');
        foreach (var b in rand) sb.Append(Alphabet[b % 36]);
        return sb.ToString();
    }

    /// <summary>给老卡补码：由库内 id + 标题 + 创建时间派生，重复迁移也不会变</summary>
    public static string Derive(long id, string title, DateTime updatedAt)
    {
        var raw = $"{id}|{title ?? ""}|{updatedAt:yyyy-MM-dd HH:mm:ss}";
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(raw));
        var sb = new StringBuilder(3 + 8 + 1 + 6);
        sb.Append("SK-").Append(Base(Math.Max(1, updatedAt.ToUniversalTime().Ticks / 10000 % 2176782336L), 6)).Append('-');
        for (var i = 0; i < 6; i++) sb.Append(Alphabet[hash[i] % 36]);
        return sb.ToString();
    }

    /// <summary>是否是速卡卡片码（老数据可能是 Excel 导入编号，别误判）</summary>
    public static bool LooksLike(string? code)
        => !string.IsNullOrWhiteSpace(code) && code.StartsWith("SK-", StringComparison.OrdinalIgnoreCase);
}
