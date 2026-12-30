using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ChatSnippet;

/// <summary>卡片内容块，与飞书服务台知识库 JSON 格式兼容：text / img / hyperlink</summary>
public sealed class ContentBlock : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name!));

    private string _type = "text";
    private string? _content;
    private string? _text;
    private string? _url;
    private string? _src;

    /// <summary>text | img | hyperlink（飞书兼容）</summary>
    public string Type { get => _type; set { _type = value; Raise(); } }

    /// <summary>text 块的文字内容（飞书键名 content）</summary>
    public string? Content { get => _content; set { _content = value; Raise(); } }

    /// <summary>hyperlink 块的显示文字（飞书键名 text）</summary>
    public string? Text { get => _text; set { _text = value; Raise(); } }

    /// <summary>hyperlink 块的链接地址</summary>
    public string? Url { get => _url; set { _url = value; Raise(); } }

    /// <summary>img 块的图片路径（本地路径或 URL，飞书键名 src）</summary>
    public string? Src { get => _src; set { _src = value; Raise(); } }

    /// <summary>img 块在飞书侧的 file_token：同步回读时先按它占住位置，等附件下载完再把本地路径填进来</summary>
    public string? Token { get; set; }

    /// <summary>img 块的文件名：没有 token 时用它对上附件</summary>
    public string? Name { get; set; }

    public double Width { get; set; }
    public double Height { get; set; }
}

/// <summary>卡片：一条可搜索、可复制发送的内容</summary>
public sealed class Card : INotifyPropertyChanged
{
    /// <summary>收藏状态变化时通知界面（卡片顶部的星标靠它即时变色，不必重建整个列表）</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public long Id { get; set; }

    /// <summary>外部导入固定编号；为空表示手工创建。用于重复导入的精确匹配。</summary>
    public string SourceId { get; set; } = "";

    /// <summary>卡片唯一码（SK- 开头）：速卡自己生成的身份，跨端同步时按它对账，不受 record_id 变化影响</summary>
    public string Uid { get; set; } = "";

    /// <summary>已上传到飞书「待校验」表的记录号；有值说明这张卡已经交上去等人工审核</summary>
    public string PendingRecordId { get; set; } = "";

    /// <summary>作者签名：谁最后一次写了这张卡（新建或编辑保存时签名，同步到飞书「作者」列）</summary>
    public string Author { get; set; } = "";

    /// <summary>最后一次签名时间</summary>
    public DateTime? AuthorAt { get; set; }

    public string Title { get; set; } = "";
    public string Cat1 { get; set; } = "";
    public string Cat2 { get; set; } = "";
    public string Cat3 { get; set; } = "";

    /// <summary>相似关键词，每行一个（对应飞书模板“相似问题”列），搜索时加权</summary>
    public string KeywordsRaw { get; set; } = "";

    public List<ContentBlock> Blocks { get; set; } = new();

    private bool _favorite;

    /// <summary>点了星标就立刻通知界面换色；不依赖整表重建</summary>
    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite == value) return;
            _favorite = value;
            Raise(nameof(Favorite));
        }
    }

    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>富文本正文（FlowDocument XamlPackage，图片内嵌 base64）；有值时优先于 Blocks</summary>
    public string RichXaml { get; set; } = "";

    /// <summary>纯文本镜像，供搜索与卡片预览使用</summary>
    public string PlainText { get; set; } = "";

    /// <summary>图片文字识别结果（Windows 系统 OCR），参与搜索但不出现在正文</summary>
    public string OcrText { get; set; } = "";

    /// <summary>已识别图片的指纹，用于判断图片是否变化过</summary>
    public string OcrKey { get; set; } = "";

    private static readonly char[] KeywordSeps = { '\n', '\r', ';', '；', '、', ',', '，' };

    [System.Text.Json.Serialization.JsonIgnore]
    public string[] KeywordList =>
        string.IsNullOrWhiteSpace(KeywordsRaw)
            ? Array.Empty<string>()
            : KeywordsRaw.Split(KeywordSeps, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [System.Text.Json.Serialization.JsonIgnore]
    public string CategoryPath
    {
        get
        {
            var parts = new[] { Cat1, Cat2, Cat3 }.Where(s => !string.IsNullOrWhiteSpace(s));
            return string.Join(" / ", parts);
        }
    }

    /// <summary>独立「复制图片」按钮仅对旧 blocks 图卡显示；富文本卡整卡复制已含图</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowImageButton => HasImage && string.IsNullOrWhiteSpace(RichXaml);

    /// <summary>富文本卡才显示「分段」按钮（飞书/微信分段粘贴队列）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRich => !string.IsNullOrWhiteSpace(RichXaml);

    /// <summary>非富文本卡：预览用纯文本</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPlain => !IsRich;

    private bool? _hasFormatting;

    /// <summary>
    /// 卡片是否真的有排版格式（加粗/斜体/删除线/下划线/链接/列表/图片/表格/底色）。
    /// 编辑器保存时纯文字卡也会被存成 XamlPackage，所以「有 RichXaml」不能当作富文本判据，
    /// 这里扫包内 Document.xaml 判真格式，结果按卡片缓存。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasFormatting => _hasFormatting ??= Services.RichTextConverter.HasFormatting(RichXaml);

    /// <summary>显示与筛选用的类型判据：真带格式才算富文本（粘贴路径仍看 IsRich，不受影响）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TypeIsRich => HasFormatting;

    [System.Text.Json.Serialization.JsonIgnore]
    public string TypeSummary
    {
        get
        {
            if (TypeIsRich) return "富文本";
            var tags = new List<string>();
            if (Blocks.Any(b => b.Type == "text")) tags.Add("文");
            if (Blocks.Any(b => b.Type == "img")) tags.Add("图");
            if (Blocks.Any(b => b.Type == "hyperlink")) tags.Add("链");
            return tags.Count == 0 ? "" : string.Join(" · ", tags);
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasImage => Blocks.Any(b => b.Type == "img" && !string.IsNullOrWhiteSpace(b.Src));

    [System.Text.Json.Serialization.JsonIgnore]
    public string FirstImageSrc =>
        Blocks.FirstOrDefault(b => b.Type == "img" && !string.IsNullOrWhiteSpace(b.Src))?.Src ?? "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string TypeLabel =>
        TypeIsRich ? "富文本" : HasImage ? "图片" : "文本";

    /// <summary>作者签名标签：卡片头带上显示「@姓名」，空则整条隐藏</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AuthorTag => string.IsNullOrWhiteSpace(Author) ? "" : "@" + Author.Trim();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasAuthor => !string.IsNullOrWhiteSpace(Author);

    /// <summary>签名悬停提示：谁在什么时候写的这张卡</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AuthorTip => HasAuthor
        ? AuthorAt is { } at ? $"作者 {Author.Trim()} · 最后签名 {at:yyyy-MM-dd HH:mm}" : $"作者 {Author.Trim()}"
        : "";

    /// <summary>富文本是默认类型，不再逐张重复贴标签；只有图片卡、纯文本卡才显示类型角标</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowTypeBadge => !TypeIsRich;

    /// <summary>卡片头部色带：富文本浅紫 / 图片浅蓝 / 文本浅灰</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string HeaderColor =>
        !string.IsNullOrWhiteSpace(RichXaml) ? "#EDE9FE" : HasImage ? "#DBEAFE" : "#E9ECF3";

    [System.Text.Json.Serialization.JsonIgnore]
    public string TypeColor =>
        !string.IsNullOrWhiteSpace(RichXaml) ? "#5B45C0" : HasImage ? "#96631A" : "#3F5FC0";

    /// <summary>类型胶囊标签底色（v1.2.5：顶部整条色带改成小标签，弱化到不抢视觉）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush TypeChipBg =>
        Band(TypeIsRich ? "#F1ECFD" : HasImage ? "#FBF3E4" : "#EEF1FD");

    /// <summary>类型胶囊标签字色：同族深字，保证对比度</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush TypeChipFg => Band(TypeColor);

    /// <summary>卡片顶部色带底色：一级分类决定色相（同分类同色），未分类按内容类型取色。统一取浅色调，避免和界面主色抢</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush BandColor => Band(BandTones[ToneIndex][0]);

    /// <summary>色带文字色：同族深色</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.Brush BandInk => Band(BandTones[ToneIndex][1]);

    private int ToneIndex
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Cat1))
            {
                var h = 0;
                foreach (var ch in Cat1) h = (h * 31 + ch) & 0x7FFFFFFF;
                return h % BandTones.Length;
            }
            return !string.IsNullOrWhiteSpace(RichXaml) ? 1 : HasImage ? 3 : 0;
        }
    }

    /// <summary>8 组「浅底 + 同族深字」，全部低饱和，和面板的浅紫灰调一致</summary>
    private static readonly string[][] BandTones =
    {
        new[] { "#EEF1FD", "#3F5FC0" }, // 蓝
        new[] { "#F1ECFD", "#6247C9" }, // 紫
        new[] { "#E7F6F3", "#0C8477" }, // 青
        new[] { "#FBF3E4", "#9B6A16" }, // 沙（原亮黄压成米色）
        new[] { "#FDEDF2", "#B8456C" }, // 玫红
        new[] { "#ECEEF8", "#4A5580" }, // 靛
        new[] { "#EAF5EA", "#367A45" }, // 绿
        new[] { "#F0F1F5", "#5C6274" }  // 灰
    };

    private static System.Windows.Media.Brush Band(string hex)
    {
        var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        return new System.Windows.Media.SolidColorBrush(c);
    }

    /// <summary>相对更新时间：刚刚 / x分钟前 / x小时前 / x天前 / MM-dd</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string RelativeTime
    {
        get
        {
            var d = DateTime.Now - UpdatedAt;
            if (d.TotalMinutes < 1) return "刚刚";
            if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}分钟前";
            if (d.TotalDays < 1) return $"{(int)d.TotalHours}小时前";
            if (d.TotalDays < 7) return $"{(int)d.TotalDays}天前";
            return UpdatedAt.ToString("MM-dd");
        }
    }

    /// <summary>精确更新时间到分钟：打开卡片、阅览框、编辑页用它（同一天多人改动靠它区分）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ExactTime => UpdatedAt.ToString("yyyy-MM-dd HH:mm");

    /// <summary>悬停提示：带秒，方便核对谁先谁后</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ExactTimeTip => "更新于 " + UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>列表卡片右上角的时间：当年显示 MM-dd HH:mm，跨年补年份；位置窄时由模板省略</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => UpdatedAt.Year == DateTime.Now.Year
        ? UpdatedAt.ToString("MM-dd HH:mm")
        : UpdatedAt.ToString("yyyy-MM-dd HH:mm");

    private string? _fullPreviewCache;

    /// <summary>完整预览文本（不截断），供悬停滚动播放使用；首次计算后缓存，避免每次刷新重建字符串</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FullPreviewText => _fullPreviewCache ??= BuildFullPreview();

    private string BuildFullPreview()
    {
        {
            if (!string.IsNullOrWhiteSpace(PlainText)) return PlainText.Trim();
            var lines = new List<string>();
            foreach (var b in Blocks)
            {
                switch (b.Type)
                {
                    case "text":
                        if (!string.IsNullOrWhiteSpace(b.Content)) lines.Add(b.Content.Trim());
                        break;
                    case "hyperlink":
                        lines.Add(string.IsNullOrWhiteSpace(b.Text) ? b.Url ?? "" : $"{b.Text} → {b.Url}");
                        break;
                    case "img":
                        lines.Add("[图片]");
                        break;
                }
            }
            return string.Join("\n", lines).Trim();
        }
    }

    private CardSearchText? _searchText;

    /// <summary>搜索用的小写镜像（标题/关键词/分类/正文/OCR/纯文本），按卡片缓存，避免每次按键重算</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CardSearchText Searcher => _searchText ??= BuildSearcher();

    private CardSearchText BuildSearcher()
    {
        var content = new System.Text.StringBuilder();
        foreach (var b in Blocks)
        {
            switch (b.Type)
            {
                case "text":
                    if (b.Content != null) content.Append(b.Content).Append('\n');
                    break;
                case "hyperlink":
                    content.Append(b.Text).Append(' ').Append(b.Url).Append('\n');
                    break;
                default:
                    if (b.Src != null) content.Append(b.Src).Append('\n');
                    break;
            }
        }
        return new CardSearchText
        {
            Title = (Title ?? "").ToLowerInvariant(),
            Keywords = (KeywordsRaw ?? "").ToLowerInvariant(),
            Category = (Cat1 + " " + Cat2 + " " + Cat3).ToLowerInvariant(),
            Content = content.ToString().ToLowerInvariant(),
            Ocr = (OcrText ?? "").ToLowerInvariant(),
            Plain = (PlainText ?? "").ToLowerInvariant()
        };
    }

    /// <summary>正文/标题等在外部被改过时清缓存（分类移动、OCR 回写等）</summary>
    public void InvalidateSearchCaches()
    {
        _searchText = null;
        _fullPreviewCache = null;
        _hasFormatting = null;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string PreviewText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(PlainText))
            {
                var t = PlainText.Replace("\r", "").Replace("\n", " ").Trim();
                return t.Length > 100 ? t[..100] + "…" : t;
            }
            foreach (var b in Blocks)
            {
                if (b.Type == "text" && !string.IsNullOrWhiteSpace(b.Content))
                {
                    var t = b.Content!.Replace("\r", "").Replace("\n", " ").Trim();
                    return t.Length > 100 ? t[..100] + "…" : t;
                }
                if (b.Type == "hyperlink")
                {
                    var t = string.IsNullOrWhiteSpace(b.Text) ? b.Url : $"{b.Text} → {b.Url}";
                    return t ?? "";
                }
            }
            return Blocks.Any(b => b.Type == "img") ? "[图片内容]" : "";
        }
    }
}

/// <summary>卡片搜索用的小写镜像，只用于 Contains 匹配，不参与序列化</summary>
public sealed class CardSearchText
{
    public string Title = "";
    public string Keywords = "";
    public string Category = "";
    public string Content = "";
    public string Ocr = "";
    public string Plain = "";
}
