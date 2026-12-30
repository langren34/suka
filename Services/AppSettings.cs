using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace ChatSnippet.Services;

/// <summary>应用设置：呼出快捷键等，保存到 %APPDATA%\ChatSnippet\settings.json</summary>
/// <remarks>
/// 只有 App Secret 与 Cookie 走 DPAPI 加密（存成 "dpapi:" 密文），其余字段是明文；
/// 下面所有「计算属性」都标了 JsonIgnore —— 否则 System.Text.Json 会把解密后的
/// Cookie 明文一起写进文件（v1.2.50 修的就是这个）。
/// </remarks>
public sealed class AppSettings
{
    // RegisterHotKey 修饰键：MOD_ALT=1 MOD_CONTROL=2 MOD_SHIFT=4 MOD_WIN=8
    public uint HotkeyModifiers { get; set; } = 1;
    public uint HotkeyKey { get; set; } = 0x53; // S

    /// <summary>自动识别图片文字（本地 PP-OCRv5 模型），识别结果参与搜索</summary>
    public bool AutoOcr { get; set; } = true;

    /// <summary>识别模型：mobile（标准，20.5 MB）/ server（高精度，164.8 MB）</summary>
    public string OcrModel { get; set; } = OcrModels.MobileId;

    /// <summary>强调色主题（v1.2.5）：purple 速卡紫 / blue Windows 11 蓝</summary>
    public string AccentTheme { get; set; } = Theme.Purple;

    /// <summary>显示迷你悬浮球（v1.2.9，默认开）；关掉后只能靠热键或托盘呼出面板</summary>
    public bool ShowBalloon { get; set; } = true;

    /// <summary>阅读模式（v1.2.13，默认关）：双击不再直接复制，改为打开只读阅览框看全文</summary>
    public bool ReadMode { get; set; }

    /// <summary>分类导航栏是否收起（v1.2.61，默认展开；收起后列表占满整行，Ctrl+B 或左侧按钮展开）</summary>
    public bool NavCollapsed { get; set; }

    /// <summary>分类导航栏宽度（拖动分隔条后记住；0 表示用默认 184）</summary>
    public double NavWidth { get; set; }

    // ---------- 剪切板历史（v1.2.0，独立功能，不影响卡片数据） ----------

    /// <summary>记录剪贴板历史（默认开）</summary>
    public bool ClipEnabled { get; set; } = true;

    /// <summary>记录上限条数（置顶不占额度）</summary>
    public int ClipMaxItems { get; set; } = 300;

    /// <summary>记录上限图片张数</summary>
    public int ClipMaxImages { get; set; } = 50;

    /// <summary>记录上限总占用（MB）</summary>
    public int ClipMaxMB { get; set; } = 50;

    /// <summary>忽略的应用（进程名，逗号分隔，如 keepass.exe,1password.exe）</summary>
    public string ClipIgnoreApps { get; set; } = "";

    /// <summary>飞书私链图片认证用的浏览器 Cookie；仅随 feishu.cn / larksuite.com / larkoffice.com 请求发送</summary>
    public string FeishuCookie { get; set; } = "";

    /// <summary>飞书租户域名（如 oyb8x9vrsv.feishu.cn），扫码登录与取图都按它走</summary>
    public string FeishuTenant { get; set; } = "";

    /// <summary>解码后的飞书 Cookie（用于展示与导入）——只给内存用，绝不落盘</summary>
    [JsonIgnore]
    public string FeishuCookiePlain => SecretBox.Unprotect(FeishuCookie);

    [JsonIgnore]
    public bool HasFeishuCookie => FeishuCookiePlain.Length > 0;

    public void SetFeishuCookie(string plain) => FeishuCookie = SecretBox.Protect((plain ?? "").Trim());

    /// <summary>飞书连接器：自建应用 App ID</summary>
    public string FeishuAppId { get; set; } = "";

    /// <summary>飞书连接器：自建应用 App Secret（DPAPI 加密后存放）</summary>
    public string FeishuAppSecret { get; set; } = "";

    /// <summary>
    /// 飞书是否可用：只认自建应用的 App ID / App Secret（应用身份）。
    /// v1.2.47 起不再有用户身份令牌通道——没有 OAuth、没有回调地址、没有扫码。
    /// </summary>
    [JsonIgnore]
    public bool FeishuConnected => HasFeishuAppCredentials;

    /// <summary>自建应用凭证是否填齐（App ID + App Secret）</summary>
    [JsonIgnore]
    public bool HasFeishuAppCredentials => FeishuAppId.Length > 0 && FeishuAppSecret.Length > 0;

    // ---------- 飞书多维表格同步（v1.2.21） ----------

    /// <summary>多维表格 app_token（base 链接里 /base/ 后面那一段）</summary>
    public string FeishuBitableAppToken { get; set; } = "";

    /// <summary>正式表 table_id：人工校验过的数据，只读下发到本地</summary>
    public string FeishuBitableTableId { get; set; } = "";

    /// <summary>
    /// 待校验表 table_id：v1.2.57 起界面与流程里已经拿掉两表模式，这个字段只为兼容旧 settings.json 保留，
    /// 代码里不再读取、同步与上传也不会用到它。
    /// </summary>
    public string FeishuBitablePendingTableId { get; set; } = "";

    /// <summary>两表模式（v1.2.57 起停用，常量留着给以后想恢复时用）</summary>
    public const string TableModeTwo = "two";

    /// <summary>单表模式：只用正式表，新建与改动都由软件直接写进正式表</summary>
    public const string TableModeSingle = "single";

    /// <summary>
    /// 表结构。v1.2.57 起只保留单表模式（仅正式表）：旧配置里存的 two 读出来也一律当 single，
    /// 界面上不再提供切换，后期要恢复两表再改这里。
    /// </summary>
    [JsonIgnore]
    public string FeishuTableMode => TableModeSingle;

    /// <summary>当前是不是只有正式表（v1.2.57 起恒为 true）</summary>
    [JsonIgnore]
    public bool FeishuSingleTable => true;

    /// <summary>
    /// 开启定时检查（v1.2.58 起不再是「到点直接落地」，而是到点只查有没有更新，有了在面板同步按钮上打红点）
    /// </summary>
    public bool FeishuSyncEnabled { get; set; }

    /// <summary>
    /// 定时检查间隔（分钟）。v1.2.58 起最小 1 小时，可选 1 小时 / 12 小时 / 1 天 / 15 天 / 30 天；
    /// 旧配置里的 1/5/10/30/60 分钟读出来一律按 1 小时处理。
    /// </summary>
    public int FeishuSyncMinutes
    {
        get => _syncMinutes;
        set => _syncMinutes = NormalizeSyncMinutes(value);
    }

    private int _syncMinutes = 60;

    /// <summary>可选的定时检查间隔（分钟）：1 小时、12 小时、1 天、15 天、30 天</summary>
    public static readonly int[] SyncIntervalChoices = { 60, 720, 1440, 21600, 43200 };

    /// <summary>对应上面的中文标签（设置页下拉用）</summary>
    public static readonly string[] SyncIntervalLabels = { "1 小时", "12 小时", "1 天", "15 天", "30 天" };

    /// <summary>把任意分钟值收敛到允许的档位：小于 1 小时按 1 小时，其余取最接近的一档</summary>
    public static int NormalizeSyncMinutes(int minutes)
    {
        if (minutes <= 60) return 60;
        var best = SyncIntervalChoices[0];
        var bestGap = Math.Abs(minutes - best);
        foreach (var choice in SyncIntervalChoices)
        {
            var gap = Math.Abs(minutes - choice);
            if (gap < bestGap) { best = choice; bestGap = gap; }
        }
        return best;
    }

    /// <summary>间隔的中文标签，给状态行用</summary>
    public static string SyncIntervalText(int minutes)
    {
        var normalized = NormalizeSyncMinutes(minutes);
        var index = Array.IndexOf(SyncIntervalChoices, normalized);
        return index >= 0 ? SyncIntervalLabels[index] : "1 小时";
    }

    /// <summary>上次同步成功时间（Unix 毫秒）</summary>
    public long FeishuLastSyncAt { get; set; }

    /// <summary>同步表是否已配置完整（正式表必备；待校验表缺省时只能单向拉取）</summary>
    [JsonIgnore]
    public bool FeishuBitableConfigured => FeishuBitableAppToken.Length > 0 && FeishuBitableTableId.Length > 0;

    /// <summary>可以做「上传」的条件：v1.2.57 起只要正式表（恒等于 FeishuBitableConfigured，名字保留给旧调用点）</summary>
    [JsonIgnore]
    public bool FeishuBitableTwoWayConfigured => FeishuBitableConfigured;

    /// <summary>
    /// 作者签名：新建或编辑卡片保存时弹窗里的默认名字，同步到飞书两张表的「作者」列。
    /// 明文存放——它不是密钥，换台电脑也得能直接看到自己叫什么。
    /// </summary>
    public string AuthorSignature { get; set; } = "";

    /// <summary>签名默认值：设置里没填就用当前 Windows 用户名</summary>
    public string SignatureOrDefault() =>
        string.IsNullOrWhiteSpace(AuthorSignature) ? Environment.UserName : AuthorSignature.Trim();

    /// <summary>
    /// 设置页保存签名这一栏时用：用户真改过才用输入框的值，
    /// 没改就采用磁盘上的最新值——否则设置页开着的时候卡片弹窗写进文件的「记住的签名」会被
    /// 这次整文件保存用旧值擦掉，用户就感觉「明明勾了记住，还是一直弹」。
    /// </summary>
    public static string MergeSignature(string? typed, string? atLoad)
    {
        var t = (typed ?? "").Trim();
        var old = (atLoad ?? "").Trim();
        return t != old ? t : Load().AuthorSignature;
    }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "settings.json");

    /// <summary>v1.2.50 之前会出现在 settings.json 里的键：已删通道的残留，或解密后的明文 Cookie</summary>
    private static readonly string[] LegacyKeys =
    {
        "FeishuCookiePlain", "HasFeishuCookie", "FeishuConnected", "HasFeishuAppCredentials",
        "FeishuBitableConfigured", "FeishuBitableTwoWayConfigured",
        "FeishuUserToken", "FeishuRefreshToken", "FeishuPreferUser", "FeishuScope",
        "FeishuTokenExpireAt", "FeishuUserName", "FeishuUserEmail", "FeishuOpenId",
        "HasFeishuUserToken", "HasFeishuRefreshToken"
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var raw = File.ReadAllText(FilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(raw) ?? new AppSettings();
                // 旧版遗留键（含明文 Cookie 字段、已删的用户令牌）在加载时清一次：按当前模型重写文件
                if (LegacyKeys.Any(k => raw.Contains("\"" + k + "\"", StringComparison.Ordinal)))
                    settings.Save();
                return settings;
            }
        }
        catch { /* 损坏时用默认 */ }
        return new AppSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch { /* 保存失败不阻断使用 */ }
    }

    public string HotkeyDisplay() => Display(HotkeyModifiers, HotkeyKey);

    public static string Display(uint mods, uint key)
    {
        var parts = new List<string>();
        if ((mods & 2) != 0) parts.Add("Ctrl");
        if ((mods & 1) != 0) parts.Add("Alt");
        if ((mods & 4) != 0) parts.Add("Shift");
        if ((mods & 8) != 0) parts.Add("Win");
        parts.Add(KeyInterop.KeyFromVirtualKey((int)key).ToString());
        return string.Join("+", parts);
    }
}



