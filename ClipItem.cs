using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChatSnippet;

/// <summary>
/// 剪切板历史一条记录。与卡片完全独立：不参与卡片搜索、分类与备份。
/// 文本内容存库；富文本（HTML+RTF）与图片存 clip-assets 目录下的单独文件。
/// </summary>
public sealed class ClipItem
{
    public long Id { get; set; }

    /// <summary>text | rich | image</summary>
    public string Kind { get; set; } = "text";

    /// <summary>内容哈希（去重用）</summary>
    public string Hash { get; set; } = "";

    /// <summary>纯文本全文（文本）/ 纯文本预览（富文本）/ 空（图片）</summary>
    public string Text { get; set; } = "";

    /// <summary>复制来源进程名，如 feishu.exe；取不到时为空</summary>
    public string Source { get; set; } = "";

    /// <summary>最近一次复制的时间（Unix 毫秒）</summary>
    public long CreatedAt { get; set; }

    public bool Pinned { get; set; }

    /// <summary>占用字节（文本为字符字节数，图片为 PNG 字节数）</summary>
    public long Bytes { get; set; }

    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>附件绝对路径（富文本 json / 图片 png / 长文本 txt），无附件为空</summary>
    public string AssetPath { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string KindLabel => Kind switch { "rich" => "富文本", "image" => "图片", _ => "文本" };

    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush KindColor => Kind switch
    {
        "rich" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6E, 0x58, 0xE2)),
        "image" => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2F, 0x86, 0xC9)),
        _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6B, 0x71, 0x86))
    };

    /// <summary>条目顶部色带底色：浅色调，和卡片同一套类型配色，但都压到低饱和</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush KindBand => Kind switch
    {
        "rich" => Tint(0xF1, 0xEC, 0xFD),
        "image" => Tint(0xFB, 0xF3, 0xE4),
        _ => Tint(0xEE, 0xF1, 0xFD)
    };

    /// <summary>色带文字色：同族深色</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush KindBandInk => Kind switch
    {
        "rich" => Tint(0x62, 0x47, 0xC9),
        "image" => Tint(0x9B, 0x6A, 0x16),
        _ => Tint(0x3F, 0x5F, 0xC0)
    };

    private static SolidColorBrush Tint(byte r, byte g, byte b) =>
        new(System.Windows.Media.Color.FromRgb(r, g, b));

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsImage => Kind == "image";

    [System.Text.Json.Serialization.JsonIgnore]
    public string SizeText => Bytes >= 1048576
        ? $"{Bytes / 1048576.0:F1} MB"
        : Bytes >= 1024 ? $"{Bytes / 1024.0:F0} KB" : $"{Bytes} B";

    /// <summary>列表里显示的一行摘要：文本取首行，图片给尺寸</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary
    {
        get
        {
            if (Kind == "image") return $"图片 {Width}×{Height}";
            var line = Text.Replace("\r", "").Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
            return line.Length == 0 ? "（空内容）" : line.Length > 120 ? line[..120] + "…" : line;
        }
    }

    /// <summary>两行预览（图片不给文字预览）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string PreviewText
    {
        get
        {
            if (Kind == "image") return "";
            var t = Text.Replace("\r\n", "\n").Trim();
            return t.Length > 400 ? t[..400] + "…" : t;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowTextPreview => Kind != "image" && PreviewText.Length > 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public string RelativeTime
    {
        get
        {
            var t = DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt).LocalDateTime;
            var span = DateTime.Now - t;
            if (span.TotalMinutes < 1) return "刚刚";
            if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟前";
            if (span.TotalDays < 1) return $"{(int)span.TotalHours} 小时前";
            if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
            return t.ToString("MM-dd HH:mm");
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MetaText
    {
        get
        {
            var parts = new List<string> { RelativeTime };
            if (!string.IsNullOrWhiteSpace(Source)) parts.Add(Source);
            parts.Add(Kind == "image" ? SizeText : $"{Text.Length} 字");
            return string.Join(" · ", parts);
        }
    }

    private ImageSource? _thumb;

    /// <summary>图片缩略图（列表用，按 160 宽解码，避免大图占内存）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ImageSource? Thumb
    {
        get
        {
            if (_thumb != null) return _thumb;
            if (!IsImage || string.IsNullOrEmpty(AssetPath) || !File.Exists(AssetPath)) return null;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(AssetPath);
                bmp.DecodePixelWidth = 240;
                bmp.EndInit();
                bmp.Freeze();
                _thumb = bmp;
            }
            catch { /* 坏图直接不给缩略图 */ }
            return _thumb;
        }
    }
}

/// <summary>待入库的一条采集结果（Watcher 读剪贴板得到）</summary>
public sealed class ClipDraft
{
    public string Kind = "text";
    public string Text = "";
    public string Html = "";
    public string Rtf = "";
    public byte[]? PngBytes;
    public int Width;
    public int Height;
    public string Source = "";
}
