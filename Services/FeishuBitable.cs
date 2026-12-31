using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ChatSnippet.Services;

/// <summary>
/// 飞书多维表格同步：把「速卡卡片库」当在线数据库，拉取记录入库、把本地新卡推成记录。
/// 只做文本（标题/分类/关键词/正文/更新时间/状态），图片附件留到后续版本。
/// </summary>
public static class FeishuBitable
{
    private const string Api = "https://open.feishu.cn/open-apis/bitable/v1/apps/";

    /// <summary>同步功能需要的最小权限点位（应用身份；v1.2.47 起只有应用身份）</summary>
    public const string Scopes =
        "offline_access contact:user.base:readonly base:app:read base:app:create base:table:create base:field:create " +
        "base:record:read base:record:retrieve base:record:create base:record:update " +
        "docs:document.media:upload docs:document.media:download";

    /// <summary>图片与富文本抽取出来的图片都落在这里，供上传与回读使用</summary>
    public static string AssetsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "feishu-assets");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    // 字段名与表内列名一一对应
    private const string FTitle = "标题";
    private const string FCat1 = "分类1";
    private const string FCat2 = "分类2";
    private const string FCat3 = "分类3";
    private const string FKeys = "关键词";
    private const string FBody = "正文";
    private const string FJson = "正文JSON";
    private const string FImages = "图片";
    private const string FTime = "更新时间";
    private const string FState = "状态";
    private const string FCode = "卡片码";
    private const string FAuthor = "作者";

    public sealed class Result
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = "";

        /// <summary>成功时的补充说明（例如测试连接时自动补建了哪些列）</summary>
        public string Note { get; set; } = "";
        public int Pulled { get; set; }
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Removed { get; set; }

        /// <summary>本地还有多少张卡在等人工校验（已提交待校验表但没进正式表）</summary>
        public int Waiting { get; set; }

        public string Summary => Ok
            ? $"正式表 {Pulled} 条记录：新增 {Created}、更新 {Updated - Removed}、删除 {Removed}；待人工校验 {Waiting} 张"
            : "同步失败：" + Error;
    }

    /// <summary>把同步权限并进用户已保存的 scope，避免老配置只申请了账号信息</summary>
    public static string MergeScope(string current)
    {
        var set = new List<string>();
        foreach (var s in (current ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!set.Contains(s)) set.Add(s);
        foreach (var s in Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!set.Contains(s)) set.Add(s);
        return string.Join(" ", set);
    }

    /// <summary>这次请求用的是哪种身份：v1.2.47 起只有「应用身份」，界面上照着说明排查</summary>
    public static string LastTokenKind { get; private set; } = "";

    private static string _appToken = "";
    private static long _appTokenExpireAt;
    private static long _appProbeAt;
    private static bool _appProbeOk;
    private static string _appProbeError = "";
    private static int _appProbeCode;

    /// <summary>
    /// 取应用身份 token（tenant_access_token）。
    /// 只要 App ID / App Secret 配好就能拿到：不依赖扫码，不存在用户令牌过期的问题。
    /// 真正能不能读写，取决于这个应用有没有被加进多维表格的协作者（权限给「可编辑」）。
    /// </summary>
    public static async Task<(string Token, string Error)> EnsureAppTokenAsync(AppSettings settings)
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        if (_appToken.Length > 0 && _appTokenExpireAt - now > 120_000) return (_appToken, "");

        var appId = settings.FeishuAppId.Trim();
        var appSecret = SecretBox.Unprotect(settings.FeishuAppSecret);
        if (appId.Length == 0 || appSecret.Length == 0) return ("", "缺少 App ID / App Secret");

        var r = await FeishuConnector.TenantTokenAsync(appId, appSecret);
        if (!r.Ok) return ("", "应用身份取 token 失败：" + r.Error);

        _appToken = r.AccessToken;
        _appTokenExpireAt = now + Math.Max(60, r.ExpiresIn) * 1000L;
        return (_appToken, "");
    }

    /// <summary>应用身份到底能不能读这张表：能读就代表它已是协作者，写基本也没问题（缓存 5 分钟）</summary>
    private static async Task<bool> AppCanReadAsync(AppSettings settings, string token)
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        if (_appProbeAt > 0 && now - _appProbeAt < 300_000) return _appProbeOk;

        var app = settings.FeishuBitableAppToken.Trim();
        var table = settings.FeishuBitableTableId.Trim();
        if (app.Length == 0 || table.Length == 0) return false;

        var (doc, err) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{table}/records/search", token,
            "{\"page_size\":1}");
        _appProbeOk = doc != null;
        _appProbeError = doc != null ? "" : err;
        _appProbeCode = doc != null ? 0 : _lastErrorCode;
        _appProbeAt = now;
        if (doc != null) doc.Dispose();
        return _appProbeOk;
    }

    /// <summary>飞书返回的这些码属于「身份/授权/协作」类问题，换另一种身份往往就通了</summary>
    private static bool IsPermissionCode(int code)
    {
        return code is 91403 or 99991672 or 99991679 or 1254003 or 1254303 or 1254304;
    }

    /// <summary>
    /// 取能用的 token：只有应用身份（tenant token）这一条路。
    /// 没有 OAuth、没有回调地址、没有用户令牌；缺权限时给出可执行的诊断。
    /// </summary>
    public static async Task<(string Token, string Error)> EnsureTokenAsync(AppSettings settings)
    {
        var (appToken, appErr) = await EnsureAppTokenAsync(settings);
        if (appToken.Length == 0)
        {
            LastTokenKind = "";
            return ("", ExplainAppBlocked(settings, false, appErr));
        }

        if (await AppCanReadAsync(settings, appToken))
        {
            LastTokenKind = "应用身份";
            return (appToken, "");
        }

        LastTokenKind = "";
        return ("", ExplainAppBlocked(settings, true, ""));
    }

    /// <summary>清掉应用身份的可读性缓存（用户刚把应用加成协作者时，让它立刻重试）</summary>
    public static void ResetAppProbe()
    {
        _appProbeAt = 0;
        _appProbeOk = false;
        _appProbeError = "";
        _appProbeCode = 0;
    }

    /// <summary>应用身份没打通时说清缺哪一步——这些都在后台点几下能解决，不需要扫码、不需要回调地址</summary>
    private static string ExplainAppBlocked(AppSettings settings, bool gotAppToken, string appErr)
    {
        var appId = settings.FeishuAppId.Trim();
        var secret = SecretBox.Unprotect(settings.FeishuAppSecret);
        if (appId.Length == 0 || secret.Length == 0)
            return "还没填 App ID / App Secret。这两个填好、再把应用加成多维表格的协作者，同步就能直接跑——不需要扫码，也不需要回调地址。";
        if (!gotAppToken)
            return "App ID / App Secret 换不到 token：" + appErr +
                   "。请确认这两个值来自同一个自建应用、且该应用已启用。";
        if (settings.FeishuBitableAppToken.Trim().Length == 0 || settings.FeishuBitableTableId.Trim().Length == 0)
            return "还没填多维表格的 app_token / table_id。打开那张多维表格，地址里 base/ 后面那段就是 app_token，表格右上「···」里能看 table_id。";

        var why = _appProbeError.Length > 0 ? "（飞书回报：" + _appProbeError + "）" : "";
        if (_appProbeError.Contains("TableId", StringComparison.OrdinalIgnoreCase))
            return "应用身份读不了这张多维表格" + why + "：table_id 不对。"
                   + "回到那张多维表格，切到「卡片（同步）」标签页，地址里 table=tbl… 那一段才是 table_id；改对就能同步。";

        var hint = _appProbeCode switch
        {
            91403 => "应用还没被加进这张多维表格：打开那张表 → 右上「···」→「更多」→「添加文档应用」→ 搜你的应用名 → 权限选「可编辑」→ 添加。",
            99991672 => "应用身份缺权限点：开发者后台「权限管理 → 开通权限」里给「应用身份」开 base:record:read、base:field:read、base:field:update（要写记录再开 base:record:create、base:record:update）。",
            99991679 => "应用身份缺权限点：到开发者后台「权限管理 → 开通权限」，给「应用身份」开 base:record:read、base:record:create、base:record:update、base:field:read、base:field:update，再发布一次版本。",
            1254003 or 1254303 or 1254304 => "应用对这张表的角色不够：按「···」→「更多」→「添加文档应用」，把权限调到「可编辑」。",
            _ => "先确认两件事：① 应用已是这张多维表格的协作者（「···」→「更多」→「添加文档应用」→「可编辑」）；② 应用身份已开通 base:record:read 等权限点。"
        };
        return "应用身份读不了这张多维表格" + why + "。" + hint + " 这一步不需要扫码，也不需要回调地址。";
    }

    /// <summary>
    /// 统一出口：只用传进来的（应用身份）token 发一次，不退回任何扫码身份——本工具的读写全走 API。
    /// </summary>
    private static async Task<(JsonDocument? Doc, string Error)> CallAsync(HttpMethod method, string url, string token, string? json)
    {
        return await CallOnceAsync(method, url, token, json);
    }

    private static async Task<(JsonDocument? Doc, string Error)> CallOnceAsync(HttpMethod method, string url, string token, string? json)
    {
        try
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() != 0)
            {
                var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "";
                _lastErrorCode = code.GetInt32();
                _lastErrorMessage = msg ?? "";
                var err = $"{code.GetInt32()} {msg}";
                doc.Dispose();
                return (null, err.Trim());
            }
            _lastErrorCode = 0;
            _lastErrorMessage = "";
            return (doc, "");
        }
        catch (Exception ex)
        {
            return (null, "网络请求失败：" + ex.Message);
        }
    }

    private static string Text(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var v)) return "";
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                return v.GetString() ?? "";
            case JsonValueKind.Number:
                return v.GetRawText();
            case JsonValueKind.Array:
                var sb = new StringBuilder();
                foreach (var seg in v.EnumerateArray())
                {
                    if (seg.ValueKind == JsonValueKind.Object && seg.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        sb.Append(t.GetString());
                    else if (seg.ValueKind == JsonValueKind.String)
                        sb.Append(seg.GetString());
                }
                return sb.ToString();
            default:
                return "";
        }
    }

    /// <summary>读附件字段：返回 (文件名, 可下载地址, file_token)。地址优先用 tmp_url，回读时再换预签名直链</summary>
    private static List<(string Name, string Url, string Token)> ReadAttachments(JsonElement fields, string name)
    {
        var list = new List<(string Name, string Url, string Token)>();
        if (!fields.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var fileName = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
            var token = item.TryGetProperty("file_token", out var ft) && ft.ValueKind == JsonValueKind.String ? ft.GetString() ?? "" : "";
            var url = "";
            foreach (var key in new[] { "tmp_url", "url" })
            {
                if (item.TryGetProperty(key, out var u) && u.ValueKind == JsonValueKind.String)
                {
                    url = u.GetString() ?? "";
                    if (url.Length > 0) break;
                }
            }
            if (token.Length == 0 && url.Contains("file_tokens=", StringComparison.Ordinal))
            {
                var rest = url.Substring(url.IndexOf("file_tokens=", StringComparison.Ordinal) + 12);
                var amp = rest.IndexOf('&');
                token = amp >= 0 ? rest.Substring(0, amp) : rest;
            }
            if (url.Length == 0) continue;
            if (fileName.Length == 0) fileName = "feishu-img.png";
            list.Add((fileName, url, token));
        }
        return list;
    }

    private static long Time(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetInt64();
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var n)) return n;
        return 0;
    }

    /// <summary>
    /// 两张表共用的标准字段顺序。新建表、补建列都按这个顺序建，
    /// 保证「待校验表」和「卡片表」列名与列位置完全一致，校验通过的行可以整行搬过去。
    /// </summary>
    public static readonly string[] CanonicalFieldOrder =
    {
        FTitle, FCat1, FCat2, FCat3, FKeys, FCode, FBody, FImages, FTime, FState, FAuthor
    };

    /// <summary>
    /// 正式表（卡片库）的状态选项：只需区分「这行还算不算数」。
    /// 速卡回读正式表时只认「已删除」，其余任何值都当作正常。
    /// </summary>
    public static readonly string[] OfficialStates = { "正常", "已删除" };

    /// <summary>
    /// 待校验表的状态选项：表里本来就都是待审的，所以只留三种真正有动作含义的值。
    /// 「待校验」= 新卡等入库；「待更新」= 已有卡的新版本等覆盖；「已退回」= 速卡唯一读取的值。
    /// </summary>
    public static readonly string[] PendingStates = { "待校验", "待更新", "已退回" };

    /// <summary>两张表状态选项的并集（文档与界面说明用，建列时按表分别取上面两套）</summary>
    public static readonly string[] CanonicalStates = { "正常", "待校验", "待更新", "已退回", "已删除" };

    /// <summary>把状态值抹平：去空格、去全角空格，便于人工手打也能认出来</summary>
    internal static string StateOf(JsonElement fields)
    {
        return Text(fields, FState).Replace(" ", "").Replace("\u3000", "").Trim();
    }

    /// <summary>这一行是否标记为删除（正式表唯一的删除通道，因为应用没有删记录权限）</summary>
    internal static bool IsDeletedState(string state)
    {
        return state == "已删除" || state == "删除";
    }

    /// <summary>这一行是否被人工退回（速卡据此放开重投）</summary>
    internal static bool IsRejectedState(string state)
    {
        return state == "已退回" || state == "退回";
    }

    /// <summary>
    /// 表里缺的列按标准顺序补上，不依赖「读字段」权限：
    /// 直接尝试建列，飞书回 1254014 FieldNameDuplicated 就说明已经有了（跳过）。
    /// 没有建列权限（Forbidden / 91403 等）时返回 NoPermission=true，由上层降级成提示，不让整个连接判失败。
    /// </summary>
    public static async Task<(List<string> Created, string Error, bool NoPermission)> EnsureColumnsAsync(AppSettings settings, string token, string tableId, string[] stateOptions)
    {
        var created = new List<string>();
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0) return (created, "", false);

        // 先读一遍现有列名：列齐的表格一个建列请求都不发，也就不会冒出「没有建列权限」的提示。
        // 读不到字段列表（没开 base:field:read）就退回「直接试建、撞重名跳过」的老办法。
        var existing = new HashSet<string>(StringComparer.Ordinal);
        var (fieldsDoc, _) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/fields?page_size=100", token, null);
        if (fieldsDoc != null)
        {
            try
            {
                if (fieldsDoc.RootElement.TryGetProperty("data", out var data)
                    && data.TryGetProperty("items", out var items)
                    && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.TryGetProperty("field_name", out var name) && name.ValueKind == JsonValueKind.String)
                            existing.Add(name.GetString() ?? "");
                    }
                }
            }
            finally
            {
                fieldsDoc.Dispose();
            }
        }

        foreach (var field in CanonicalFieldOrder)
        {
            if (existing.Contains(field)) continue;
            var type = field == FImages ? 17 : field == FTime ? 5 : field == FState ? 3 : 1;
            var payload = new Dictionary<string, object>
            {
                ["field_name"] = field,
                ["type"] = type
            };
            if (type == 5)
            {
                payload["property"] = new Dictionary<string, object>
                {
                    ["date_formatter"] = "yyyy/MM/dd HH:mm",
                    ["auto_fill"] = false
                };
            }
            else if (type == 3)
            {
                // 状态列的选项按表给：正式表只留「正常 / 已删除」，待校验表只留「待校验 / 待更新 / 已退回」
                var opts = (stateOptions != null && stateOptions.Length > 0) ? stateOptions : CanonicalStates;
                var options = new List<Dictionary<string, object>>();
                foreach (var s in opts)
                    options.Add(new Dictionary<string, object> { ["name"] = s });
                payload["property"] = new Dictionary<string, object> { ["options"] = options };
            }

            var body = JsonSerializer.Serialize(payload);
            var (doc, _) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{table}/fields", token, body);
            if (doc != null)
            {
                doc.Dispose();
                created.Add(field);
                continue;
            }
            if (_lastErrorCode == 1254014) continue; // 字段已存在
            // 没建列权限：表里已经建好这些列的人根本不需要它，别把整次连接判死
            if (IsPermissionCode(_lastErrorCode) || _lastErrorMessage.Contains("Forbidden", StringComparison.OrdinalIgnoreCase))
                return (created, "", true);
            return (created, $"补建「{field}」失败：{_lastErrorMessage}", false);
        }
        return (created, "", false);
    }

    /// <summary>
    /// 「更新时间」列的显示精度：飞书日期列有自带的显示格式，早先建列的表可能只显示到日，
    /// 表里看着谁都一样，同一天多人改动就分不出先后。这里在不缺列的前提下把格式补到「年月日 时:分」。
    /// 列不存在 / 读不到字段 / 没有字段改权限，一律静默跳过，不算错误。
    /// </summary>
    public static async Task<(bool Changed, string Note, string Error)> AlignTimeFormatAsync(
        AppSettings settings, string token, string tableId)
    {
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0) return (false, "", "");

        const string want = "yyyy/MM/dd HH:mm";
        var (doc, _) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/fields?page_size=100", token, null);
        if (doc == null) return (false, "", "");

        var fieldId = "";
        var current = "";
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return (false, "", "");
            foreach (var it in items.EnumerateArray())
            {
                if (!it.TryGetProperty("field_name", out var fn) || fn.ValueKind != JsonValueKind.String) continue;
                if (fn.GetString() != FTime) continue;
                fieldId = it.TryGetProperty("field_id", out var fid) && fid.ValueKind == JsonValueKind.String
                    ? fid.GetString() ?? "" : "";
                if (it.TryGetProperty("property", out var prop) && prop.ValueKind == JsonValueKind.Object
                    && prop.TryGetProperty("date_formatter", out var df) && df.ValueKind == JsonValueKind.String)
                    current = df.GetString() ?? "";
                break;
            }
        }
        if (fieldId.Length == 0) return (false, "", "");
        if (current.Contains('H')) return (false, "", "");   // 已经带时分，不动

        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["field_name"] = FTime,
            ["type"] = 5,
            ["property"] = new Dictionary<string, object> { ["date_formatter"] = want, ["auto_fill"] = false }
        });
        var (pdoc, perror) = await CallAsync(HttpMethod.Put, $"{Api}{app}/tables/{table}/fields/{fieldId}", token, body);
        if (pdoc == null)
        {
            // 提交内容与现状一致时飞书回 DataNotChange，按「本来就对」处理
            if (perror.Contains("DataNotChange", StringComparison.OrdinalIgnoreCase)
                || perror.Contains("1254606", StringComparison.Ordinal))
                return (false, "", "");
            if (IsPermissionCode(_lastErrorCode)) return (false, "", "");
            return (false, "", $"「更新时间」改成显示到分钟失败：{perror}");
        }
        pdoc.Dispose();
        return (true, $"「更新时间」列已改为显示到分钟（{want}）", "");
    }

    /// <summary>最近一次 CallAsync 的业务错误码/文案，供上层判断「已存在」这类可忽略的失败</summary>
    private static int _lastErrorCode;
    private static string _lastErrorMessage = "";

    /// <summary>连接测试时状态列被收敛的结果（没动过就是空串）</summary>
    public static string LastStateAlignNote { get; private set; } = "";

    /// <summary>
    /// 把状态列的多余选项收掉，只留 <paramref name="keep"/> 里那几个。
    /// 两条安全线：
    /// ① 更新选项时带上原来的 option id —— 飞书才认「这是同一个选项」，只传 name 会被当成删掉再新建，
    ///    行里原有的值会被清空（这条踩过一次，注释留住）；
    /// ② 只要还有记录在用这个选项，就不删它，留给人工处理。
    /// 需要字段读 / 改权限（应用身份开通 base:field:read + base:field:update 即可）；没有权限就静默跳过。
    /// </summary>
    public static async Task<(bool Changed, string Note, string Error)> AlignStateOptionsAsync(
        AppSettings settings, string token, string tableId, string[] keep)
    {
        LastStateAlignNote = "";
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0 || keep == null || keep.Length == 0) return (false, "", "");

        var (doc, _) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/fields?page_size=100", token, null);
        if (doc == null) return (false, "", ""); // 读不到字段列表就跳过，不算错误

        var fieldId = "";
        var options = new List<(string Id, string Name, int Color)>();
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return (false, "", "");
            foreach (var it in items.EnumerateArray())
            {
                if (!it.TryGetProperty("field_name", out var fn) || fn.ValueKind != JsonValueKind.String) continue;
                if (fn.GetString() != FState) continue;
                fieldId = it.TryGetProperty("field_id", out var fid) && fid.ValueKind == JsonValueKind.String
                    ? fid.GetString() ?? "" : "";
                if (it.TryGetProperty("property", out var prop) && prop.ValueKind == JsonValueKind.Object
                    && prop.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var o in opts.EnumerateArray())
                    {
                        var id = o.TryGetProperty("id", out var oid) && oid.ValueKind == JsonValueKind.String ? oid.GetString() ?? "" : "";
                        var name = o.TryGetProperty("name", out var on) && on.ValueKind == JsonValueKind.String ? on.GetString() ?? "" : "";
                        var color = o.TryGetProperty("color", out var oc) && oc.ValueKind == JsonValueKind.Number ? oc.GetInt32() : -1;
                        if (name.Length > 0) options.Add((id, name, color));
                    }
                }
                break;
            }
        }
        if (fieldId.Length == 0) return (false, "", "");

        var keepSet = new HashSet<string>(keep, StringComparer.Ordinal);
        var sameCount = options.Count(o => keepSet.Contains(o.Name));
        if (sameCount == keep.Length && options.Count == sameCount) return (false, "", ""); // 本来就干净

        // 先看哪些状态值正被记录用着，在用的一律不删
        var used = new HashSet<string>(StringComparer.Ordinal);
        var (rows, listError) = await ListAsync(settings, token, table);
        if (listError.Length == 0)
            foreach (var (_, fields) in rows)
            {
                var s = StateOf(fields);
                if (s.Length > 0) used.Add(s);
            }

        var payloadOptions = new List<Dictionary<string, object>>();
        foreach (var k in keep)
            payloadOptions.Add(OptionPayload(options, k, keepSet));
        var keptBecauseUsed = new List<string>();
        foreach (var o in options)
        {
            if (keepSet.Contains(o.Name) || !used.Contains(o.Name)) continue;
            payloadOptions.Add(OptionPayload(options, o.Name, keepSet));
            keptBecauseUsed.Add(o.Name);
        }

        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["field_name"] = FState,
            ["type"] = 3,
            ["property"] = new Dictionary<string, object> { ["options"] = payloadOptions }
        });
        var (pdoc, perror) = await CallAsync(HttpMethod.Put, $"{Api}{app}/tables/{table}/fields/{fieldId}", token, body);
        if (pdoc == null)
        {
            // 1254606 / DataNotChange：提交的选项与现状完全相同，飞书没做任何改动——这不是失败，是「本来就一致」。
            // 最常见的原因就是：多出来的选项还有记录在用，一个也删不掉，于是提交内容与现状一模一样。
            if (perror.Contains("DataNotChange", StringComparison.OrdinalIgnoreCase)
                || perror.Contains("1254606", StringComparison.Ordinal))
            {
                if (keptBecauseUsed.Count == 0) return (false, "", "");
                var keptNote = $"状态选项保持原样（「{string.Join("、", keptBecauseUsed)}」还有记录在用）";
                LastStateAlignNote = keptNote;
                return (false, keptNote, "");
            }
            return (false, "", "改状态选项失败：" + perror);
        }
        pdoc.Dispose();

        var note = $"状态选项已收敛为「{string.Join(" / ", keep)}」";
        if (keptBecauseUsed.Count > 0) note += $"；「{string.Join("、", keptBecauseUsed)}」还有记录在用，先留着";
        LastStateAlignNote = note;
        return (true, note, "");
    }

    /// <summary>拼一个选项：原来就有的话带上原 id 与颜色（带 id 才不会把已有值清空）</summary>
    private static Dictionary<string, object> OptionPayload(List<(string Id, string Name, int Color)> options, string name, HashSet<string> keepSet)
    {
        var hit = options.FirstOrDefault(o => o.Name == name);
        var dict = new Dictionary<string, object>
        {
            ["name"] = name,
            ["color"] = hit.Name == name ? hit.Color : Math.Max(0, keepSet.Count)
        };
        if (hit.Name == name && hit.Id.Length > 0) dict["id"] = hit.Id;
        return dict;
    }

    /// <summary>连接测试：正式表必测，待校验表配了就一起测</summary>
    public static async Task<Result> TestAsync(AppSettings settings)
    {
        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return new Result { Error = err };
        var app = settings.FeishuBitableAppToken.Trim();
        var table = settings.FeishuBitableTableId.Trim();
        if (app.Length == 0 || table.Length == 0) return new Result { Error = "请先填写多维表格 app_token 与正式表 table_id" };

        var (doc, error) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{table}/records/search", token,
            "{\"page_size\":1}");
        if (doc == null) return new Result { Error = "正式表：" + error };
        doc.Dispose();
        var warnings = new List<string>();
        var (addedOfficial, officialError, officialNoPerm) = await EnsureColumnsAsync(settings, token, table, OfficialStates);
        if (officialNoPerm)
            warnings.Add("正式表没有「建列」权限（缺 base:field:create，或应用在表里不是「可编辑」）：表里列齐了就不用管，缺列请按手册手工补");
        else if (officialError.Length > 0)
            warnings.Add("正式表补列失败：" + officialError);

        var pendingTable = settings.FeishuBitablePendingTableId.Trim();
        var addedPending = new List<string>();
        if (!settings.FeishuSingleTable && pendingTable.Length > 0)
        {
            var (pdoc, perror) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{pendingTable}/records/search", token,
                "{\"page_size\":1}");
            if (pdoc == null) return new Result { Error = "待校验表：" + perror };
            pdoc.Dispose();
            var (add, pendErr, pendNoPerm) = await EnsureColumnsAsync(settings, token, pendingTable, PendingStates);
            if (pendNoPerm)
                warnings.Add("待校验表没有「建列」权限：列齐了就不用管");
            else if (pendErr.Length > 0)
                warnings.Add("待校验表补列失败：" + pendErr);
            addedPending = add;
        }
        var patches = new List<string>();
        if (addedOfficial.Count > 0) patches.Add("正式表补建 " + string.Join("、", addedOfficial));
        if (addedPending.Count > 0) patches.Add("待校验表补建 " + string.Join("、", addedPending));

        // 顺便把状态列里用不到的多余选项收掉（有字段读写权限才会真的动，没权限就跳过）
        var alignNotes = new List<string>();
        var (_, oNote, oErr) = await AlignStateOptionsAsync(settings, token, table, OfficialStates);
        if (oNote.Length > 0) alignNotes.Add("正式表" + oNote);
        else if (oErr.Length > 0) alignNotes.Add("正式表" + oErr);
        if (!settings.FeishuSingleTable && pendingTable.Length > 0)
        {
            var (_, pNote, pErr) = await AlignStateOptionsAsync(settings, token, pendingTable, PendingStates);
            if (pNote.Length > 0) alignNotes.Add("待校验表" + pNote);
            else if (pErr.Length > 0) alignNotes.Add("待校验表" + pErr);
        }

        // 顺便把「更新时间」列的显示精度补到分钟：只显示到日的表，同一天多人改动看不出先后
        var (_, timeNote, timeErr) = await AlignTimeFormatAsync(settings, token, table);
        if (timeNote.Length > 0) alignNotes.Add("正式表" + timeNote);
        else if (timeErr.Length > 0) warnings.Add(timeErr);

        var notes = new List<string>();
        if (patches.Count > 0) notes.Add("已" + string.Join("；", patches));
        if (alignNotes.Count > 0) notes.Add(string.Join("；", alignNotes));
        if (warnings.Count > 0) notes.Add(string.Join("；", warnings));
        if (LastTokenKind.Length > 0) notes.Add("当前使用" + LastTokenKind);
        return new Result { Ok = true, Note = string.Join("；", notes) };
    }

    /// <summary>读一条记录的字段（直接按 record_id 取，不走 search 索引，写得马上就能读回来）</summary>
    public static async Task<(JsonElement Fields, string Error)> GetRecordAsync(AppSettings settings, string token, string tableId, string recordId)
    {
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        var id = (recordId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0 || id.Length == 0) return (default, "参数不全");
        var (doc, error) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/records/{id}", token, null);
        if (doc == null) return (default, error);
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("record", out var rec)
                || !rec.TryGetProperty("fields", out var fields))
                return (default, "返回里没有记录");
            return (fields.Clone(), "");
        }
    }

    /// <summary>读出指定表里的全部记录</summary>
    public static async Task<(List<(string Id, JsonElement Fields)> Items, string Error)> ListAsync(AppSettings settings, string token, string tableId)
    {
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        var items = new List<(string, JsonElement)>();
        string pageToken = "";
        for (var page = 0; page < 40; page++)
        {
            var body = pageToken.Length == 0
                ? "{\"page_size\":500}"
                : $"{{\"page_size\":500,\"page_token\":{JsonSerializer.Serialize(pageToken)}}}";
            var (doc, error) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{table}/records/search", token, body);
            if (doc == null) return (items, error);
            using (doc)
            {
                var root = doc.RootElement;
                if (!root.TryGetProperty("data", out var data)) break;
                if (data.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in arr.EnumerateArray())
                    {
                        if (!it.TryGetProperty("fields", out var fields)) continue;
                        var id = it.TryGetProperty("record_id", out var rid) && rid.ValueKind == JsonValueKind.String
                            ? rid.GetString() ?? "" : "";
                        if (id.Length == 0) continue;
                        items.Add((id, fields.Clone()));
                    }
                }
                var more = data.TryGetProperty("has_more", out var hm) && hm.ValueKind == JsonValueKind.True;
                pageToken = data.TryGetProperty("page_token", out var pt) && pt.ValueKind == JsonValueKind.String
                    ? pt.GetString() ?? "" : "";
                if (!more || pageToken.Length == 0) break;
            }
        }
        return (items, "");
    }

    /// <summary>
    /// 组装一条记录的 fields。
    /// 「正文」保留纯文本给人看；「正文JSON」放结构化正文（段落/强调/链接/图片）；
    /// 图片走附件字段，先逐张换 file_token 再写进去。
    /// </summary>
    /// <summary>最近一次组装字段时真实上传成功的图片数、上传失败的说明（供界面上报）</summary>
    public static int LastImageUploaded { get; private set; }
    public static int LastImageInline { get; private set; }
    public static string LastImageWarning { get; private set; } = "";

    /// <summary>飞书报「字段不存在」（1254045）：通常是表里少了一列，去掉这一列再试即可</summary>
    private static bool IsFieldNameMissing(int code, string error) =>
        code == 1254045 || (error ?? "").Contains("FieldNameNotFound", StringComparison.Ordinal);

    /// <summary>正式表里出现了不该有的状态值（例如从待校验表复制过来的「待校验」）：只提示，不改数据</summary>
    public static string LastStateWarning { get; private set; } = "";

    /// <summary>
    /// 表里没有「作者」列（应用没有建列权限、人工又没加）时置位：之后这张表的写入不再带作者，免得每张卡都失败一次。
    /// 用户在飞书里补上「作者」列后重启速卡即可自动恢复。
    /// </summary>
    public static bool AuthorColumnMissing { get; private set; }

    private static async Task<(string Json, int Images, string Error)> FieldsJsonAsync(
        string app, string token, Card card, string state, bool uploadImages, bool includeAuthor = true)
    {
        var doc = FeishuCardJson.Build(card, AssetsDir);
        var imageCount = 0;
        var inlineCount = 0;
        var budget = 80000; // 正文单元格约 10 万字符，留点余量给文字
        var imageErrors = new List<string>();
        LastImageUploaded = 0;
        LastImageWarning = "";

        if (uploadImages)
        {
            foreach (var block in doc.blocks.Where(b => b.t == "img").ToList())
            {

                var src = block.src ?? "";
                if (src.Length == 0 || !File.Exists(src)) continue;

                var (fileToken, imgError) = await FeishuMedia.UploadImageAsync(app, token, src);
                if (fileToken.Length == 0)
                {
                    App.Log($"图片上传失败（应用身份令牌长度={token.Length}）：{imgError}");
                }
                if (fileToken.Length == 0)
                {
                    // 没有上传素材权限（或上传失败）时退一步：把图片压小内嵌进 JSON，照样能同步过去
                    var dataUrl = FeishuMedia.ToInlineDataUrl(src, Math.Min(40000, budget));
                    if (dataUrl.Length > 0)
                    {
                        block.url = dataUrl;
                        budget -= dataUrl.Length;
                        inlineCount++;
                        continue;
                    }
                    imageErrors.Add(imgError + (imgError.Contains("没有上传素材的权限") ? "，且这张图太大装不进正文（正文单元格约 10 万字符）" : ""));
                    continue;
                }
                block.token = fileToken;
                imageCount++;
            }
        }

        var attachments = doc.blocks
            .Where(b => b.t == "img" && !string.IsNullOrWhiteSpace(b.token))
            .Select(b => new Dictionary<string, object?> { ["file_token"] = b.token })
            .ToList();

        // 图片已经进了附件字段，JSON 里不再带本机路径（跨端没意义，也会泄露路径）
        foreach (var img in doc.blocks.Where(b => b.t == "img")) img.src = null;

        var fields = new Dictionary<string, object?>
        {
            [FTitle] = card.Title,
            [FCat1] = card.Cat1,
            [FCat2] = card.Cat2,
            [FCat3] = card.Cat3,
            [FKeys] = card.KeywordsRaw,
            // 正文列直接放 JSON：纯文本在 JSON 的 plain 里，结构在 blocks/rich 里
            [FBody] = FeishuCardJson.Serialize(doc),
            [FTime] = new DateTimeOffset(card.UpdatedAt.ToUniversalTime()).ToUnixTimeMilliseconds(),
            [FState] = state,
            [FCode] = card.Uid
        };
        if (includeAuthor && !AuthorColumnMissing && !string.IsNullOrWhiteSpace(card.Author))
            fields[FAuthor] = card.Author.Trim();
        if (attachments.Count > 0) fields[FImages] = attachments;

        var json = JsonSerializer.Serialize(new Dictionary<string, object> { ["fields"] = fields });
        var error = imageErrors.Count == 0 ? "" : string.Join("；", imageErrors.Distinct());
        LastImageUploaded = imageCount;
        LastImageInline = inlineCount;
        LastImageWarning = error;
        return (json, imageCount, error);
    }

    /// <summary>往指定表建一条记录，返回 record_id；失败返回 ("", 错误)</summary>
    internal static async Task<(string RecordId, string Error)> CreateRecordAsync(
        string app, string table, string token, Card card, string state)
    {
        var url = $"{Api}{app}/tables/{table}/records";
        var (fields, _, _) = await FieldsJsonAsync(app, token, card, state, true);
        var (doc, error) = await CallAsync(HttpMethod.Post, url, token, fields);
        // 表里没有「作者」列（应用没有建列权限、人工又没加）：去掉作者再试一次，别让一个可选列把上传判死
        if (doc == null && IsFieldNameMissing(_lastErrorCode, error) && !AuthorColumnMissing)
        {
            AuthorColumnMissing = true;
            App.Log("表里没有「作者」列，这次上传不带作者；在飞书补上「作者」列后重启速卡即可带上。");
            (fields, _, _) = await FieldsJsonAsync(app, token, card, state, true, includeAuthor: false);
            (doc, error) = await CallAsync(HttpMethod.Post, url, token, fields);
        }
        if (doc == null) return ("", error);
        using (doc)
        {
            var recId = doc.RootElement.TryGetProperty("data", out var data)
                        && data.TryGetProperty("record", out var rec)
                        && rec.TryGetProperty("record_id", out var rid) && rid.ValueKind == JsonValueKind.String
                ? rid.GetString() ?? "" : "";
            return (recId, recId.Length == 0 ? "返回体里没有 record_id" : "");
        }
    }

    /// <summary>一条待落地的变更（来自正式表）：新增 / 更新 / 删除</summary>
    public sealed class ChangeItem
    {
        public string Kind { get; init; } = "new"; // new / update / remove
        public string RecordId { get; init; } = "";
        public string Code { get; init; } = "";
        public string Title { get; init; } = "";
        public string Cat1 { get; init; } = "";
        public string Cat2 { get; init; } = "";
        public string Cat3 { get; init; } = "";
        public string Keywords { get; init; } = "";
        public string Body { get; init; } = "";
        public string Json { get; init; } = "";
        public string Author { get; init; } = "";
        /// <summary>按 JSON 重建出来的富文本包（XamlPackage base64）；图片已落地本地，空表示这张卡不是富文本</summary>
        public string RichXaml { get; set; } = "";
        public List<ContentBlock>? Blocks { get; set; }
        public DateTime When { get; init; }
        public Card? Local { get; init; }
        /// <summary>v1.2.56：本地图片文件丢了，这条只是补图，正文没变</summary>
        public bool Repair { get; init; }

        /// <summary>预览窗口勾选状态</summary>
        public bool Selected { get; set; } = true;

        public string KindText => Kind switch { "new" => "新增", "update" => "更新", "remove" => "删除", _ => Kind };
        public string DateText => When == DateTime.MinValue ? "" : When.ToString("MM-dd HH:mm");
        public string CatText
        {
            get
            {
                var parts = new[] { Cat1, Cat2, Cat3 }.Where(s => !string.IsNullOrWhiteSpace(s));
                var text = string.Join(" / ", parts);
                return text.Length == 0 ? "未分类" : text;
            }
        }
    }

    /// <summary>把勾选中的变更写进本地库（不联网）；返回 新增/更新/删除 条数</summary>
    public static (int Created, int Updated, int Removed) Apply(CardStore store, IEnumerable<ChangeItem> items)
    {
        var created = 0;
        var updated = 0;
        var removed = 0;
        foreach (var item in items)
        {
            if (item.Kind == "remove")
            {
                if (item.Local == null) continue;
                store.Delete(item.Local.Id);
                removed++;
                continue;
            }

            if (item.Kind == "update" && item.Local != null)
            {
                var card = item.Local;
                var bodyChanged = item.Body != (card.PlainText ?? "");
                card.Title = string.IsNullOrWhiteSpace(item.Title) ? "(无标题)" : item.Title;
                card.Cat1 = item.Cat1;
                card.Cat2 = item.Cat2;
                card.Cat3 = item.Cat3;
                card.KeywordsRaw = item.Keywords;
                if (bodyChanged || item.Repair)
                {
                    card.PlainText = item.Body;
                    // 从飞书拉回来的正文一律用「按 JSON 重建的富文本包」：字号/字色/图片位置都在，
                    // 重建不出来（老记录没有 rich 结构）才退回纯文本块
                    // 纯补图的情况正文没动，别把原来能显示的富文本清空
                    if (bodyChanged || item.RichXaml.Length > 0) card.RichXaml = item.RichXaml;
                    card.Blocks = item.Blocks is { Count: > 0 }
                        ? item.Blocks
                        : new List<ContentBlock> { new() { Type = "text", Content = item.Body } };
                }
                if (string.IsNullOrWhiteSpace(card.Uid) && item.Code.Length > 0) card.Uid = item.Code;
                if (item.Author.Length > 0) { card.Author = item.Author; card.AuthorAt = item.When; }
                card.SourceId = item.RecordId;
                card.PendingRecordId = "";
                card.UpdatedAt = item.When;
                card.InvalidateSearchCaches();
                store.Save(card);
                updated++;
                continue;
            }

            var fresh = new Card
            {
                Title = string.IsNullOrWhiteSpace(item.Title) ? "(无标题)" : item.Title,
                Cat1 = item.Cat1,
                Cat2 = item.Cat2,
                Cat3 = item.Cat3,
                KeywordsRaw = item.Keywords,
                SourceId = item.RecordId,
                Uid = item.Code,
                Author = item.Author,
                AuthorAt = item.Author.Length > 0 ? item.When : null,
                PlainText = item.Body,
                RichXaml = item.RichXaml,
                Blocks = item.Blocks is { Count: > 0 }
                    ? item.Blocks
                    : new List<ContentBlock> { new() { Type = "text", Content = item.Body } },
                UpdatedAt = item.When
            };
            store.Save(fresh);
            created++;
        }
        return (created, updated, removed);
    }

    /// <summary>v1.2.56：这一轮同步顺带清了几个没人引用的图片缓存（给日志/结果用）</summary>
    public static string LastCacheCleanup { get; private set; } = "";

    /// <summary>待落地的一条：先判断要不要，再只为它下载图片、重建富文本</summary>
    private sealed class PendingPull
    {
        public ChangeItem Item = new();
        public string Json = "";
        public List<ContentBlock>? Blocks;
        public List<(int Para, ContentBlock Block)> Images = new();
        public List<(string Name, string Url, string Token)> Attachments = new();
    }

    /// <summary>
    /// 拉正式表算差量，不落地：手动同步拿这份清单给预览窗口勾选。
    /// v1.2.56 改成两遍：第一遍只读字段算「要不要」（标题/正文/更新时间/状态，纯本地计算），
    /// 第二遍只为真要落地的条目下载图片、重建富文本——内容没变的行不再白下 12 MB 图片。
    /// v1.2.58 起 checkOnly=true 时只做第一遍：定时检查只要知道「有没有更新」，
    /// 不下图片、不重建富文本（条目里的 Blocks/RichXaml 为空，只用于判断条数）。
    /// </summary>
    public static async Task<(List<ChangeItem> Items, int Scanned, string Error)> FetchAsync(
        AppSettings settings, CardStore store, bool checkOnly = false)
    {
        var changes = new List<ChangeItem>();
        LastImageWarning = "";
        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return (changes, 0, err);

        // 先照上一轮落地后的本地库清一遍没人用的图片（老版本按时间戳命名，同步一次就多一整套副本）
        LastCacheCleanup = "";

        var (rows, listError) = await ListAsync(settings, token, settings.FeishuBitableTableId.Trim());
        if (listError.Length > 0) return (changes, 0, "读取正式表失败：" + listError);

        var bySource = new Dictionary<string, Card>(StringComparer.Ordinal);
        foreach (var card in store.Cards)
            if (card.SourceId.StartsWith("rec", StringComparison.Ordinal) && !bySource.ContainsKey(card.SourceId))
                bySource[card.SourceId] = card;

        LastStateWarning = "";
        var oddStates = new List<string>();
        var pending = new List<PendingPull>();

        // ===== 第一遍：便宜的判断，不碰网络 =====
        foreach (var (id, fields) in rows)
        {
            var code = Text(fields, FCode).Trim();
            var state = StateOf(fields);
            if (state.Length > 0 && !IsDeletedState(state) && state != "正常") oddStates.Add(state);
            var match = store.FindByUid(code) ?? (bySource.TryGetValue(id, out var byId) ? byId : null);
            var title = Text(fields, FTitle);
            var author = Text(fields, FAuthor).Trim();
            var rawBody = Text(fields, FBody);
            var json = Text(fields, FJson);
            if (json.Length == 0 && rawBody.TrimStart().StartsWith("{", StringComparison.Ordinal)) json = rawBody;
            var body = rawBody;
            var tabs = Time(fields, FTime);
            var when = tabs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(tabs).LocalDateTime : DateTime.Now;

            if (IsDeletedState(state))
            {
                if (match != null)
                    changes.Add(new ChangeItem
                    {
                        Kind = "remove", RecordId = id, Code = code, Title = match.Title, When = when, Local = match
                    });
                continue;
            }

            List<ContentBlock>? blocks = null;
            List<(int Para, ContentBlock Block)> imgMeta = new();
            if (json.Length > 0)
            {
                var parsed = FeishuCardJson.ParseEx(json, out var meta);
                blocks = parsed.Blocks;
                imgMeta = meta;
                if (parsed.Plain.Length > 0) body = parsed.Plain; // 本地正文只存纯文本，JSON 留在飞书侧
            }

            if (match == null)
            {
                pending.Add(new PendingPull
                {
                    Json = json,
                    Blocks = blocks,
                    Images = imgMeta,
                    Attachments = ReadAttachments(fields, FImages),
                    Item = new ChangeItem
                    {
                        Kind = "new", RecordId = id, Code = code, Title = title, Cat1 = Text(fields, FCat1),
                        Cat2 = Text(fields, FCat2), Cat3 = Text(fields, FCat3), Keywords = Text(fields, FKeys),
                        Body = body, Json = json, Blocks = blocks, When = when, Author = author
                    }
                });
                continue;
            }

            var justPromoted = match.PendingRecordId.Length > 0; // 待校验 → 正式表
            var cat1 = Text(fields, FCat1);
            var cat2 = Text(fields, FCat2);
            var cat3 = Text(fields, FCat3);
            // 本地图片文件被清掉了（换电脑、手滑删目录、老版本清理误伤）：正文没变也得补回来
            var repair = HasMissingImages(match);
            // 分类列不是系统修改时间，直接在正式表改名不会让「更新时间」自动前进。
            // 分类差异独立进入差量；应用变更时以正式表为准，收敛后不会重复出现。
            if (justPromoted || repair || ShouldPull(match, when, title, body, cat1, cat2, cat3))
                pending.Add(new PendingPull
                {
                    Json = json,
                    Blocks = blocks,
                    Images = imgMeta,
                    Attachments = ReadAttachments(fields, FImages),
                    Item = new ChangeItem
                    {
                        Kind = "update", RecordId = id, Code = code, Title = title, Cat1 = cat1,
                        Cat2 = cat2, Cat3 = cat3, Keywords = Text(fields, FKeys),
                        Body = body, Json = json, Blocks = blocks, When = when, Author = author, Local = match, Repair = repair
                    }
                });
        }

        // ===== 第二遍：只为待落地的条目取图（4 路并发），再重建富文本 =====
        // 只是「到点查一下有没有更新」时跳过这一步：不下图片，条目里的 Blocks 为空，只用来计数
        if (pending.Count > 0 && !checkOnly) await FillMediaAsync(pending, token);
        foreach (var p in pending) changes.Add(p.Item);

        if (oddStates.Count > 0)
        {
            var kinds = string.Join("、", oddStates.Distinct().Take(4));
            LastStateWarning = $"正式表里有 {oddStates.Count} 行状态不是「正常 / 已删除」（出现了：{kinds}），" +
                               "已按正常处理；建议在飞书里把这些行改成「正常」，免得以后分不清哪行已入库。";
        }
        return (changes, rows.Count, "");
    }

    /// <summary>本地卡片里的图片文件还在不在（有一张丢了就算缺）</summary>
    private static bool HasMissingImages(Card card)
    {
        foreach (var block in card.Blocks)
        {
            if (block.Type != "img" || string.IsNullOrWhiteSpace(block.Src)) continue;
            var src = block.Src;
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            try { if (!File.Exists(src)) return true; }
            catch { return true; }
        }
        return false;
    }

    /// <summary>本地卡片里还在引用的图片文件名（清缓存用）</summary>
    private static HashSet<string> ReferencedAssetNames(CardStore store)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in store.Cards)
        {
            foreach (var block in card.Blocks)
            {
                if (block.Type != "img" || string.IsNullOrWhiteSpace(block.Src)) continue;
                try { keep.Add(Path.GetFileName(block.Src)); } catch { /* 路径怪就跳过 */ }
            }
        }
        return keep;
    }

    /// <summary>给待落地的条目下载附件图片（并发 4 路），然后把富文本按 JSON 重建</summary>
    private static async Task FillMediaAsync(List<PendingPull> pending, string token)
    {
        var slots = new SemaphoreSlim(4);
        var warnings = new System.Collections.Concurrent.ConcurrentBag<string>();
        var tasks = new List<Task>();
        foreach (var p in pending)
        {
            tasks.Add(Task.Run(async () =>
            {
                var downloaded = new List<(string Name, string Path, string Token)>();
                foreach (var att in p.Attachments)
                {
                    await slots.WaitAsync();
                    try
                    {
                        var (direct, resolveError) = await FeishuMedia.ResolveDownloadUrlAsync(att.Url, token);
                        if (direct.Length == 0)
                        {
                            warnings.Add($"换直链失败 {att.Name}：{resolveError}");
                            App.Log($"同步图片失败（换直链）{att.Name}：{resolveError}");
                            continue;
                        }
                        var (path, downloadError) = await FeishuMedia.DownloadAsync(direct, AssetsDir, att.Name, att.Token);
                        if (path.Length == 0)
                        {
                            warnings.Add($"下载失败 {att.Name}：{downloadError}");
                            App.Log($"同步图片失败（下载）{att.Name}：{downloadError}");
                            continue;
                        }
                        downloaded.Add((att.Name, path, att.Token));
                    }
                    finally { slots.Release(); }
                }

                var blocks = p.Blocks;
                if (downloaded.Count > 0)
                {
                    blocks ??= new List<ContentBlock>();
                    foreach (var (name, path, fileToken) in downloaded)
                    {
                        // 优先按 file_token 找占位块，其次按文件名；找不到才追加到末尾
                        var slot = blocks.FirstOrDefault(b => b.Type == "img" && string.IsNullOrEmpty(b.Src)
                            && ((fileToken.Length > 0 && b.Token == fileToken)
                                || (!string.IsNullOrEmpty(b.Name) && b.Name == name)));
                        if (slot != null)
                        {
                            slot.Src = path;
                            slot.Token = null;
                            continue;
                        }
                        blocks.Add(new ContentBlock { Type = "img", Src = path });
                    }
                    // 没拉下来的图会留下空 Src 的占位块，删掉免得界面出现空图
                    blocks.RemoveAll(b => b.Type == "img" && string.IsNullOrEmpty(b.Src));
                    p.Item.Blocks = blocks;
                }

                // 没有上传权限时图片是以 data URL 内嵌在 JSON 里的，这里落成本地文件（按内容哈希命名，重复的不再写盘）
                if (blocks != null)
                    for (var i = 0; i < blocks.Count; i++)
                    {
                        var b = blocks[i];
                        if (b.Type != "img" || b.Src == null || !b.Src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                            continue;
                        await slots.WaitAsync();
                        try
                        {
                            var (path, _) = await FeishuMedia.DownloadAsync(b.Src, AssetsDir, $"内嵌图片{i + 1}.jpg");
                            if (path.Length > 0) b.Src = path;
                        }
                        finally { slots.Release(); }
                    }

                // 图片都落地之后再按 JSON 重建富文本包：字号/字色/底色/加粗斜体/链接/列表/图片位置一起还原
                p.Item.RichXaml = p.Json.Length > 0 ? (FeishuCardJson.RebuildRich(p.Json, p.Images) ?? "") : "";
            }));
        }
        try { await Task.WhenAll(tasks); } catch (Exception ex) { App.Log("同步取图异常：" + ex.Message); }
        slots.Dispose();
        if (!warnings.IsEmpty) LastImageWarning = string.Join("；", warnings.Take(3));
    }


    /// <summary>
    /// 单卡上传（卡片编辑器里的「上传」按钮）。
    /// 两表模式：提交到待校验表等人审；未提交过 → 新建一条，提交过 → 覆盖那条并重置为「待校验」；
    /// 已进正式表的卡，改动作为「待更新」再交一条，人工核对后替换正式表同卡片码那条。
    /// 单表模式：直接写正式表——新卡建一行，已有卡覆盖同一行，状态一律「正常」。
    /// </summary>
    public static async Task<(bool Ok, string Message)> UploadCardAsync(AppSettings settings, CardStore store, Card card)
    {
        if (card.Id == 0) return (false, "先把卡片保存一次，再上传。");

        var single = settings.FeishuSingleTable;
        var formalTable = settings.FeishuBitableTableId.Trim();
        var pendingTable = settings.FeishuBitablePendingTableId.Trim();
        if (formalTable.Length == 0) return (false, "还没有填正式表 table_id（设置 → 连接器 → 多维表格同步）。");
        if (!single && pendingTable.Length == 0) return (false, "还没有填待校验表 table_id（设置 → 连接器 → 多维表格同步）。");

        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return (false, err);

        if (string.IsNullOrWhiteSpace(card.Uid)) { card.Uid = CardCode.New(); store.Save(card); }
        var app = settings.FeishuBitableAppToken.Trim();
        var inPublished = card.SourceId.StartsWith("rec", StringComparison.Ordinal);

        if (single) return await UploadIntoFormalAsync(app, token, formalTable, store, card, inPublished);


        // 已经在正式表里的卡片：改动一律再交一条「待更新」到待校验表，正式表保持只读
        if (inPublished)
        {
            const string updateState = "待更新";

            // 本地没记着待校验表行号时，先按卡片码在待校验表里对一次，找到就复用它，免得同一张卡堆出好几条
            if (card.PendingRecordId.Length == 0)
            {
                var (pendingRows, _) = await ListAsync(settings, token, pendingTable);
                var same = pendingRows.FirstOrDefault(r => Text(r.Fields, "卡片码") == card.Uid);
                if (same.Id != null && same.Id.Length > 0)
                {
                    card.PendingRecordId = same.Id;
                    store.SetPendingRecordId(card, same.Id);
                }
            }

            if (card.PendingRecordId.Length > 0)
            {
                var (uOk, uError) = await UpdateRecordAsync(app, pendingTable, token, card.PendingRecordId, card, updateState);
                var uGone = uError.Contains("record not found", StringComparison.OrdinalIgnoreCase)
                            || uError.Contains("RecordIdNotFound", StringComparison.OrdinalIgnoreCase)
                            || _lastErrorCode == 200;
                if (!uOk && uGone)
                {
                    card.PendingRecordId = "";
                    store.SetPendingRecordId(card, "");
                }
                else if (uOk)
                {
                    return (true, $"这次改动已交到待校验表（{card.PendingRecordId}，状态「待更新」）{ImageNote()}；" +
                                  $"人工核对后用它替换正式表里同卡片码那条（{card.SourceId}）。");
                }
                else
                {
                    return (false, "更新待校验表失败：" + uError);
                }
            }

            var (uRecId, uCreateError) = await CreateRecordAsync(app, pendingTable, token, card, updateState);
            if (uRecId.Length == 0) return (false, "写入待校验表失败：" + uCreateError);
            store.SetPendingRecordId(card, uRecId);
            return (true, $"这次改动已交到待校验表（{uRecId}，状态「待更新」）{ImageNote()}；" +
                          $"人工核对后用它替换正式表里同卡片码那条（{card.SourceId}）。");
        }

        if (card.PendingRecordId.Length > 0)
        {
            var (ok, error) = await UpdateRecordAsync(app, pendingTable, token, card.PendingRecordId, card, "待校验");
            var gone = error.Contains("record not found", StringComparison.OrdinalIgnoreCase)
                       || error.Contains("RecordIdNotFound", StringComparison.OrdinalIgnoreCase)
                       || _lastErrorCode == 200;
            if (!ok && gone)
            {
                card.PendingRecordId = "";
                store.SetPendingRecordId(card, "");
            }            else if (ok)
            {
                return (true, $"已更新待校验表里的这条记录（{card.PendingRecordId}）{ImageNote()}，状态重置为「待校验」。");
            }
            else
            {
                return (false, "更新待校验表失败：" + error);
            }
        }

        var (recId, createError) = await CreateRecordAsync(app, pendingTable, token, card, "待校验");
        if (recId.Length == 0) return (false, "写入待校验表失败：" + createError);
        store.SetPendingRecordId(card, recId);
        return (true, $"已提交到待校验表（{recId}）{ImageNote()}，等人工校验后并入正式表。");
    }

    /// <summary>
    /// 单表模式：新建写一行、已有卡覆盖同一行，状态一律「正常」。
    /// 那一行被人在飞书里删掉时（找到不到记录），清掉本地记录号再按新卡写一行。
    /// </summary>
    private static async Task<(bool Ok, string Message)> UploadIntoFormalAsync(
        string app, string token, string table, CardStore store, Card card, bool inPublished)
    {
        // 之前在两表模式下留的待校验记录号，单表模式用不上，顺手清掉
        if (card.PendingRecordId.Length > 0) store.SetPendingRecordId(card, "");

        if (inPublished)
        {
            var (ok, error) = await UpdateRecordAsync(app, table, token, card.SourceId, card, "正常");
            if (ok)
                return (true, $"已覆盖正式表里的这条记录（{card.SourceId}，状态「正常」）{ImageNote()}。");

            var gone = error.Contains("record not found", StringComparison.OrdinalIgnoreCase)
                       || error.Contains("RecordIdNotFound", StringComparison.OrdinalIgnoreCase)
                       || _lastErrorCode == 200;
            if (!gone) return (false, "更新正式表失败：" + error);
            store.SetSourceId(card, ""); // 行已经不在了，当作新卡重写一行
        }

        var (recId, createError) = await CreateRecordAsync(app, table, token, card, "正常");
        if (recId.Length == 0) return (false, "写入正式表失败：" + createError);
        store.SetSourceId(card, recId);
        return (true, $"已直接写入正式表（{recId}，状态「正常」）{ImageNote()}，不需要人工复核。");
    }

    /// <summary>「含 N 张图片 / 图片没传上去」这类补充说明</summary>
    private static string ImageNote()
    {
        var ok = LastImageUploaded > 0 ? $"，含 {LastImageUploaded} 张图片（附件）" : "";
        var inline = LastImageInline > 0 ? $"，含 {LastImageInline} 张图片（内嵌进正文）" : "";
        var bad = LastImageWarning.Length > 0 ? $"，图片未上传：{LastImageWarning}" : "";
        return ok + inline + bad;
    }

    /// <summary>
    /// 表里一行的定位信息：记录号 + 该行的「更新时间」毫秒戳，外加标题与三级分类。
    /// 带上这三项是为了识别「本地时间戳没变、但字段已经和表里不一样」的改动——重命名/移动分类就走这条路。
    /// </summary>
    private readonly struct TableRow
    {
        public TableRow(string recId, long timeMs) { RecId = recId; TimeMs = timeMs; Title = ""; Cat1 = ""; Cat2 = ""; Cat3 = ""; }
        public TableRow(string recId, long timeMs, string title, string cat1, string cat2, string cat3)
        {
            RecId = recId; TimeMs = timeMs; Title = title ?? ""; Cat1 = cat1 ?? ""; Cat2 = cat2 ?? ""; Cat3 = cat3 ?? "";
        }
        public string RecId { get; }
        public long TimeMs { get; }
        public string Title { get; }
        public string Cat1 { get; }
        public string Cat2 { get; }
        public string Cat3 { get; }

        /// <summary>表里这一行的标题/分类与本地卡不一样（都去掉首尾空格比较）</summary>
        public bool DiffersFrom(Card card) =>
            !string.Equals(Title.Trim(), (card.Title ?? "").Trim(), StringComparison.Ordinal)
            || !string.Equals(Cat1.Trim(), (card.Cat1 ?? "").Trim(), StringComparison.Ordinal)
            || !string.Equals(Cat2.Trim(), (card.Cat2 ?? "").Trim(), StringComparison.Ordinal)
            || !string.Equals(Cat3.Trim(), (card.Cat3 ?? "").Trim(), StringComparison.Ordinal);
    }

    /// <summary>批量上传要做的事：表里没有的新卡，和本地比表里新的已改卡</summary>
    private sealed class UploadPlan
    {
        public List<Card> NewCards { get; } = new();
        public List<(Card Card, string RecId)> Changed { get; } = new();
        public int Total => NewCards.Count + Changed.Count;
    }

    /// <summary>
    /// 批量上传的一条待办（v1.2.72）：给预览清单用——哪张卡、算新建还是覆盖、覆盖时表里那一行的记录号。
    /// <see cref="Selected"/> 由预览窗维护，默认全选；上传时只取勾中的。
    /// </summary>
    public sealed class UploadItem
    {
        public Card Card { get; init; } = null!;
        public bool IsNew { get; init; }
        public string RecId { get; init; } = "";
        public bool Selected { get; set; } = true;

        public string ActionText => IsNew ? "新建" : "覆盖";
    }

    /// <summary>把勾选清单分成「要新建的」和「要覆盖的」，上传与自测共用这一份分组规则</summary>
    private static (List<Card> News, List<(Card Card, string RecId)> Changes) SplitPicked(
        IEnumerable<UploadItem> picked)
    {
        var news = new List<Card>();
        var changes = new List<(Card, string)>();
        foreach (var it in picked)
        {
            if (it.IsNew) news.Add(it.Card);
            else changes.Add((it.Card, it.RecId));
        }
        return (news, changes);
    }

    /// <summary>模拟「用户在清单里勾选了一部分」之后的分组结果（--upload-pick-test 用，不发网络请求）</summary>
    internal static (int News, int Changes) SplitPickedForTest(IEnumerable<UploadItem> picked)
    {
        var (news, changes) = SplitPicked(picked);
        return (news.Count, changes.Count);
    }

    /// <summary>
    /// 读一遍目标表，按「记录号」和「卡片码」各建一份索引，值是该行的更新时间。
    /// 批量上传前用它核对：既要知道表里有没有这张卡，也要知道表里那一行是不是比本地旧。
    /// </summary>
    private static async Task<(Dictionary<string, TableRow> ByRec, Dictionary<string, TableRow> ByCode, string Error)>
        TableIndexAsync(AppSettings settings, string token, string table)
    {
        var (rows, error) = await ListAsync(settings, token, table);
        var byRec = new Dictionary<string, TableRow>(StringComparer.Ordinal);
        var byCode = new Dictionary<string, TableRow>(StringComparer.Ordinal);
        foreach (var (rid, fields) in rows)
        {
            var row = new TableRow(rid, Time(fields, FTime),
                Text(fields, FTitle), Text(fields, FCat1), Text(fields, FCat2), Text(fields, FCat3));
            if (rid.Length > 0) byRec[rid] = row;
            var code = Text(fields, FCode).Trim();
            if (code.Length > 0) byCode[code] = row;
        }
        return (byRec, byCode, error);
    }

    /// <summary>这张卡在表里对应哪一行：先认记录号，再退到卡片码（老数据兜底）；表里没有返回 null</summary>
    private static TableRow? FindRow(Card card, Dictionary<string, TableRow> byRec, Dictionary<string, TableRow> byCode)
    {
        var sid = card.SourceId ?? "";
        if (sid.StartsWith("rec", StringComparison.Ordinal) && byRec.TryGetValue(sid, out var byId)) return byId;
        if (!string.IsNullOrWhiteSpace(card.Uid) && byCode.TryGetValue(card.Uid, out var byUid)) return byUid;
        return null;
    }

    /// <summary>
    /// 算这一轮批量上传要干什么：表里没有的 → 新建一行；表里有但本地时间更新 → 覆盖那一行。
    /// 时间比较跟同步同口径（本地比表里新 1 秒以上才算改过），免得把别人的新版本冲掉。
    /// </summary>
    private static UploadPlan BuildPlan(CardStore store, bool single,
        Dictionary<string, TableRow> byRec, Dictionary<string, TableRow> byCode)
    {
        var plan = new UploadPlan();
        foreach (var card in store.Cards)
        {
            if (!single && !string.IsNullOrWhiteSpace(card.PendingRecordId)) continue;
            if (string.IsNullOrWhiteSpace(card.Title) && string.IsNullOrWhiteSpace(card.FullPreviewText)) continue;
            var row = FindRow(card, byRec, byCode);
            if (row == null) { plan.NewCards.Add(card); continue; }
            var localMs = new DateTimeOffset(card.UpdatedAt.ToUniversalTime()).ToUnixTimeMilliseconds();
            // 时间新的算改过；时间一样但标题/分类已经和表里不同的也算——改分类名不会动卡片的更新时间，
            // 只比时间的话这类改动会被判成「和表里一致」，点批量上传看着像没反应
            if (localMs > row.Value.TimeMs + 1000 || row.Value.DiffersFrom(card))
                plan.Changed.Add((card, row.Value.RecId));
        }
        return plan;
    }

    /// <summary>拉取差量：标题/正文仍按远端时间判断；分类字段直接比较，避免正式表单改分类时不被发现。</summary>
    private static bool ShouldPull(Card match, DateTime when, string title, string body,
        string cat1, string cat2, string cat3)
    {
        var categoryChanged = cat1 != (match.Cat1 ?? "") || cat2 != (match.Cat2 ?? "") || cat3 != (match.Cat3 ?? "");
        if (categoryChanged) return true;
        var textChanged = title != match.Title || body != (match.PlainText ?? "");
        return when > match.UpdatedAt.AddSeconds(1) && textChanged;
    }

    internal static bool ShouldPullForTest(Card match, DateTime when, string title, string body,
        string cat1, string cat2, string cat3) => ShouldPull(match, when, title, body, cat1, cat2, cat3);

    /// <summary>
    /// 自测用（--upload-plan-test）：拿一组「表里已有的行」直接算这一轮要上传什么，不发任何网络请求。
    /// 用来验证「本地改了卡片/改了分类名 → 点批量上传能识别出来」这类判断，不用连着飞书。
    /// </summary>
    internal static (int NewCount, int ChangedCount) PlanForTest(
        CardStore store, IEnumerable<(string RecId, long TimeMs, string Title, string Cat1, string Cat2, string Cat3)> rows)
    {
        var byRec = new Dictionary<string, TableRow>(StringComparer.Ordinal);
        var byCode = new Dictionary<string, TableRow>(StringComparer.Ordinal);
        foreach (var r in rows)
            if (r.RecId.Length > 0) byRec[r.RecId] = new TableRow(r.RecId, r.TimeMs, r.Title, r.Cat1, r.Cat2, r.Cat3);
        var plan = BuildPlan(store, true, byRec, byCode);
        return (plan.NewCards.Count, plan.Changed.Count);
    }

    /// <summary>
    /// 批量上传前先算清单（v1.2.72）：读一遍表，列出这一轮能上传哪些卡——表里没有的算新建，
    /// 本地比表里新或标题/分类不一样的算覆盖。返回的列表给预览窗勾选用，默认全选。
    /// </summary>
    public static async Task<(List<UploadItem> Items, string Error)> PlanUploadAsync(
        AppSettings settings, CardStore store)
    {
        var single = settings.FeishuSingleTable;
        var table = single ? settings.FeishuBitableTableId.Trim() : settings.FeishuBitablePendingTableId.Trim();
        if (table.Length == 0)
            return (new List<UploadItem>(), single ? "还没有填正式表 table_id。" : "还没有填待校验表 table_id。");
        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return (new List<UploadItem>(), err);
        var (byRec, byCode, indexError) = await TableIndexAsync(settings, token, table);
        if (indexError.Length > 0)
            return (new List<UploadItem>(), (single ? "读不到正式表现有内容：" : "读不到待校验表现有内容：") + indexError);
        var plan = BuildPlan(store, single, byRec, byCode);
        var items = new List<UploadItem>(plan.Total);
        foreach (var card in plan.NewCards) items.Add(new UploadItem { Card = card, IsNew = true });
        foreach (var (card, recId) in plan.Changed) items.Add(new UploadItem { Card = card, IsNew = false, RecId = recId });
        return (items, "");
    }

    /// <summary>数一下要上传多少张（新卡 / 改过的卡），面板确认框用这个数，会先读一次表</summary>
    public static async Task<(int NewCount, int ChangedCount, string Error)> CountPendingAsync(
        AppSettings settings, CardStore store)
    {
        var single = settings.FeishuSingleTable;
        var table = single ? settings.FeishuBitableTableId.Trim() : settings.FeishuBitablePendingTableId.Trim();
        if (table.Length == 0)
            return (0, 0, single ? "还没有填正式表 table_id。" : "还没有填待校验表 table_id。");
        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return (0, 0, err);
        var (byRec, byCode, indexError) = await TableIndexAsync(settings, token, table);
        if (indexError.Length > 0)
            return (0, 0, (single ? "读不到正式表现有内容：" : "读不到待校验表现有内容：") + indexError);
        var plan = BuildPlan(store, single, byRec, byCode);
        return (plan.NewCards.Count, plan.Changed.Count, "");
    }

    /// <summary>
    /// 批量上传（首页上传按钮与设置页「全部写入正式表」共用，单轮上限 200 张）：
    /// 表里没有的卡新建一行；本地改过、表里还是旧版本的卡覆盖同一行（同卡片码不新增行）。
    /// 两表模式下新建进待校验表。
    /// <paramref name="picked"/> 不为空时只上传这些（用户在预览清单里勾选的结果），不再重新算一遍清单。
    /// </summary>
    public static async Task<(int Created, int Updated, int Failed, int Total, string Error)> UploadAllAsync(
        AppSettings settings, CardStore store, IReadOnlyList<UploadItem>? picked = null)
    {
        var single = settings.FeishuSingleTable;
        var targetTable = single ? settings.FeishuBitableTableId.Trim() : settings.FeishuBitablePendingTableId.Trim();
        if (targetTable.Length == 0)
            return (0, 0, 0, 0, single ? "还没有填正式表 table_id。" : "还没有填待校验表 table_id。");
        var (token, err) = await EnsureTokenAsync(settings);
        if (token.Length == 0) return (0, 0, 0, 0, err);

        List<Card> news;
        List<(Card Card, string RecId)> changes;
        if (picked != null)
        {
            // 已经算过清单（预览窗勾选）：直接用勾中的这些，不再读表重算，免得用户勾完看到的内容又变了
            (news, changes) = SplitPicked(picked);
        }
        else
        {
            // 先读一遍目标表现有的行（记录号 + 卡片码 + 那行的更新时间）：
            // 只按本地 SourceId 判断会漏——表被清空/删行、或本地改了内容但表里还是旧版，都会看着「没反应」。
            var (byRec, byCode, indexError) = await TableIndexAsync(settings, token, targetTable);
            if (indexError.Length > 0)
                return (0, 0, 0, 0, (single ? "读不到正式表现有内容：" : "读不到待校验表现有内容：") + indexError);
            var plan = BuildPlan(store, single, byRec, byCode);
            news = plan.NewCards;
            changes = plan.Changed;
        }
        if (news.Count + changes.Count == 0) return (0, 0, 0, 0, "");

        var app = settings.FeishuBitableAppToken.Trim();
        var budget = 200;
        news = news.Take(budget).ToList();
        budget -= news.Count;
        changes = changes.Take(budget).ToList();

        var created = 0;
        var updated = 0;
        var failed = 0;
        var lastError = "";
        foreach (var card in news)
        {
            if (string.IsNullOrWhiteSpace(card.Uid)) { card.Uid = CardCode.New(); store.Save(card); }
            var (recId, error) = await CreateRecordAsync(app, targetTable, token, card, single ? "正常" : "待校验");
            if (recId.Length == 0) { failed++; lastError = error; continue; }
            if (single) store.SetSourceId(card, recId);
            else store.SetPendingRecordId(card, recId);
            created++;
        }
        foreach (var (card, recId) in changes)
        {
            if (string.IsNullOrWhiteSpace(card.Uid)) { card.Uid = CardCode.New(); store.Save(card); }
            (bool Ok, string Error) upd;
            try
            {
                upd = await UpdateRecordAsync(app, targetTable, token, recId, card, single ? "正常" : "待校验");
            }
            catch (Exception ex)
            {
                upd = (false, ex.Message);
            }
            if (upd.Ok)
            {
                if (single) store.SetSourceId(card, recId);
                updated++;
                continue;
            }
            // 那一行已经不在了：按新卡重写一行
            if (upd.Error.Contains("not found", StringComparison.OrdinalIgnoreCase)
                || upd.Error.Contains("RecordIdNotFound", StringComparison.OrdinalIgnoreCase)
                || _lastErrorCode == 200)
            {
                var (newId, createError) = await CreateRecordAsync(app, targetTable, token, card, single ? "正常" : "待校验");
                if (newId.Length > 0)
                {
                    if (single) store.SetSourceId(card, newId);
                    else store.SetPendingRecordId(card, newId);
                    updated++;
                    continue;
                }
                lastError = createError;
            }
            else lastError = upd.Error;
            failed++;
        }
        return (created, updated, failed, news.Count + changes.Count, failed > 0 ? lastError : "");
    }

    /// <summary>更新指定表里的一条记录</summary>
    internal static async Task<(bool Ok, string Error)> UpdateRecordAsync(string app, string table, string token, string recordId, Card card, string state)
    {
        var url = $"{Api}{app}/tables/{table}/records/{recordId}";
        var (fields, _, _) = await FieldsJsonAsync(app, token, card, state, true);
        var (doc, error) = await CallAsync(HttpMethod.Put, url, token, fields);
        if (doc == null && IsFieldNameMissing(_lastErrorCode, error) && !AuthorColumnMissing)
        {
            AuthorColumnMissing = true;
            App.Log("表里没有「作者」列，这次更新不带作者；在飞书补上「作者」列后重启速卡即可带上。");
            (fields, _, _) = await FieldsJsonAsync(app, token, card, state, true, includeAuthor: false);
            (doc, error) = await CallAsync(HttpMethod.Put, url, token, fields);
        }
        if (doc == null) return (false, error);
        doc.Dispose();
        return (true, "");
    }

    /// <summary>只改一条记录的「状态」列（自测收尾、运维清理用，不动其它字段）</summary>
    internal static async Task<(bool Ok, string Error)> SetRecordStateAsync(string app, string table, string token, string recordId, string state)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["fields"] = new Dictionary<string, object> { [FState] = state }
        });
        var (doc, error) = await CallAsync(HttpMethod.Put, $"{Api}{app}/tables/{table}/records/{recordId}", token, body);
        if (doc == null) return (false, error);
        doc.Dispose();
        return (true, "");
    }

    /// <summary>探测某个身份能不能读指定表（自测/排查用）</summary>
    internal static async Task<(bool Ok, string Error)> ProbeReadAsync(AppSettings settings, string token, string tableId)
    {
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0 || token.Length == 0) return (false, "参数不全");
        var (doc, error) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{table}/records/search", token, "{\"page_size\":1}");
        if (doc == null) return (false, error);
        doc.Dispose();
        return (true, "");
    }

    /// <summary>探测某个身份能不能读字段列表（需要 base:field:read 或 bitable:app:readonly）</summary>
    internal static async Task<(bool Ok, string Error, int Count)> ProbeFieldsAsync(AppSettings settings, string token, string tableId)
    {
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0 || token.Length == 0) return (false, "参数不全", 0);
        var (doc, error) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/fields?page_size=100", token, null);
        if (doc == null) return (false, error, 0);
        var count = 0;
        using (doc)
        {
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                count = items.GetArrayLength();
        }
        return (true, "", count);
    }

    /// <summary>读状态列当前的选项名（收敛后核对用）</summary>
    internal static async Task<(List<string> Names, string Error)> StateOptionsAsync(AppSettings settings, string token, string tableId)
    {
        var names = new List<string>();
        var app = settings.FeishuBitableAppToken.Trim();
        var table = (tableId ?? "").Trim();
        if (app.Length == 0 || table.Length == 0 || token.Length == 0) return (names, "参数不全");
        var (doc, error) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{table}/fields?page_size=100", token, null);
        if (doc == null) return (names, error);
        using (doc)
        {
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var it in items.EnumerateArray())
                {
                    if (!it.TryGetProperty("field_name", out var fn) || fn.ValueKind != JsonValueKind.String) continue;
                    if (fn.GetString() != FState) continue;
                    if (it.TryGetProperty("property", out var prop) && prop.ValueKind == JsonValueKind.Object
                        && prop.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                        foreach (var o in opts.EnumerateArray())
                            if (o.TryGetProperty("name", out var on) && on.ValueKind == JsonValueKind.String)
                                names.Add(on.GetString() ?? "");
                    break;
                }
        }
        return (names, "");
    }

    /// <summary>读文本/单选列的值（给自测与外部核对用）</summary>
    internal static string FieldText(JsonElement fields, string name) => Text(fields, name);

    /// <summary>
    /// 一次完整同步（定时同步 / 勾了「自动同步」时用）：拉正式表 → 全量落地 → 处理被退回的卡。
    /// 上传不再由同步触发，改由卡片编辑器里的「上传」按钮单张手动提交。
    /// </summary>
    public static async Task<Result> SyncAsync(AppSettings settings, CardStore store)
    {
        var result = new Result();
        var (changes, scanned, error) = await FetchAsync(settings, store);
        if (error.Length > 0) { result.Error = error; return result; }
        result.Pulled = scanned;

        var (created, updated, removed) = Apply(store, changes);
        result.Created = created;
        result.Updated = updated + removed;

        // 待校验表：只读状态，人工标了「已退回」且这张卡之后又改过，就清标记，让用户能重新上传
        // 单表模式没有这张表，整段跳过
        var pendingTable = settings.FeishuBitablePendingTableId.Trim();
        if (!settings.FeishuSingleTable && pendingTable.Length > 0)
        {
            var (token, tokenError) = await EnsureTokenAsync(settings);
            if (tokenError.Length == 0)
            {
                var (pendingItems, pendingError) = await ListAsync(settings, token, pendingTable);
                if (pendingError.Length == 0)
                {
                    foreach (var (rid, fields) in pendingItems)
                    {
                        if (!IsRejectedState(StateOf(fields))) continue;
                        var code = Text(fields, FCode).Trim();
                        var card = store.FindByUid(code)
                                   ?? store.Cards.FirstOrDefault(c => string.Equals(c.PendingRecordId, rid, StringComparison.Ordinal));
                        if (card == null) continue;
                        var tabs = Time(fields, FTime);
                        var when = tabs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(tabs).LocalDateTime : DateTime.MinValue;
                        if (card.UpdatedAt > when) store.SetPendingRecordId(card, ""); // 改过才允许重投
                    }
                }
            }
        }

        result.Waiting = settings.FeishuSingleTable
            ? 0
            : store.Cards.Count(c => !string.IsNullOrWhiteSpace(c.PendingRecordId) && !c.SourceId.StartsWith("rec", StringComparison.Ordinal));

        var notes = new List<string>();
        // 顺手清掉没人引用的图片缓存（老版本每回合同步都新建一整套时间戳副本）。
        // 只认真正的卡片库：自测 / 临时库跑到这里不能拿它当依据，否则会把正式库里在用的图删掉。
        LastCacheCleanup = "";
        var mainDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "cards.db");
        if (store.Cards.Count > 0 && string.Equals(Path.GetFullPath(store.DatabasePath), Path.GetFullPath(mainDb), StringComparison.OrdinalIgnoreCase))
        {
            var (cleaned, freedBytes) = FeishuMedia.CleanupAssets(AssetsDir, ReferencedAssetNames(store));
            if (cleaned > 0) LastCacheCleanup = $"清理了 {cleaned} 个没用的图片缓存（{freedBytes / 1048576.0:0.0} MB）";
        }
        if (LastCacheCleanup.Length > 0) notes.Add(LastCacheCleanup);
        if (LastImageWarning.Length > 0) notes.Add("部分图片没拉下来：" + LastImageWarning);
        if (LastStateWarning.Length > 0) notes.Add(LastStateWarning);
        if (notes.Count > 0) result.Note = string.Join("；", notes);

        result.Ok = result.Error.Length == 0;
        if (result.Ok) settings.FeishuLastSyncAt = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        settings.Save();
        return result;
    }

    /// <summary>从分享链接里抠 app_token / table_id，省得用户自己去翻 URL</summary>
    // ===================== 测试连接：分项诊断 + 两表字段核对 =====================

    /// <summary>一列的标准定义：字段名、飞书类型值、类型中文名</summary>
    public sealed class FieldSpec
    {
        public string Name { get; set; } = "";
        public int Type { get; set; }
        public string TypeLabel { get; set; } = "";
    }

    public static readonly FieldSpec[] SpecFields =
    {
        new FieldSpec { Name = FTitle, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FCat1, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FCat2, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FCat3, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FKeys, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FCode, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FBody, Type = 1, TypeLabel = "多行文本" },
        new FieldSpec { Name = FImages, Type = 17, TypeLabel = "附件" },
        new FieldSpec { Name = FTime, Type = 5, TypeLabel = "日期" },
        new FieldSpec { Name = FState, Type = 3, TypeLabel = "单选" },
        new FieldSpec { Name = FAuthor, Type = 1, TypeLabel = "多行文本" }
    };

    public sealed class DiagStep
    {
        public bool Ok { get; set; }
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Badge { get; set; } = "";
    }

    public sealed class DiagTable
    {
        public string Title { get; set; } = "";
        public string TableId { get; set; } = "";
        public bool Reachable { get; set; }
        public bool FieldsRead { get; set; }
        public string Kind { get; set; } = "";
        public string Error { get; set; } = "";
        public int Columns { get; set; }
        public List<string> Names { get; set; } = new();
        public List<string> Missing { get; set; } = new();
        public List<string> Extra { get; set; } = new();
        public List<string> WrongType { get; set; } = new();
        public List<string> StateNotes { get; set; } = new();
        /// <summary>「更新时间」列的显示格式提示（只到日就说明表里看不出时分）</summary>
        public string TimeNote { get; set; } = "";
    }

    public sealed class DiagReport
    {
        public bool Ok { get; set; }
        public string Kind { get; set; } = "";
        public string Headline { get; set; } = "";
        public string Verdict { get; set; } = "";
        public string Advice { get; set; } = "";
        public string TokenKind { get; set; } = "";
        public List<DiagStep> Steps { get; set; } = new();
        public List<DiagTable> Tables { get; set; } = new();
        public List<string> CrossNotes { get; set; } = new();

        public string PlainText()
        {
            var sb = new StringBuilder();
            sb.AppendLine(Headline);
            if (Verdict.Length > 0) sb.AppendLine(Verdict);
            if (Advice.Length > 0) sb.AppendLine("怎么办：" + Advice);
            foreach (var s in Steps)
                sb.AppendLine((s.Ok ? "✓ " : "✗ ") + s.Title + (s.Badge.Length > 0 ? "[" + s.Badge + "]" : "")
                              + (s.Detail.Length > 0 ? "：" + s.Detail : ""));
            foreach (var t in Tables)
            {
                sb.AppendLine("— " + t.Title + (t.TableId.Length > 0 ? " " + t.TableId : ""));
                if (!t.Reachable) { sb.AppendLine("  读不了：" + t.Error); continue; }
                if (!t.FieldsRead) { sb.AppendLine("  读不到字段列表：" + t.Error); continue; }
                sb.AppendLine("  共 " + t.Columns + " 列：" + string.Join("、", t.Names));
                if (t.Missing.Count > 0) sb.AppendLine("  缺列：" + string.Join("、", t.Missing));
                if (t.WrongType.Count > 0) sb.AppendLine("  类型不对：" + string.Join("、", t.WrongType));
                if (t.Extra.Count > 0) sb.AppendLine("  多余（速卡不用）：" + string.Join("、", t.Extra));
                foreach (var n in t.StateNotes) sb.AppendLine("  状态列：" + n);
                if (t.TimeNote.Length > 0) sb.AppendLine("  更新时间：" + t.TimeNote);
            }
            foreach (var n in CrossNotes) sb.AppendLine("× " + n);
            sb.AppendLine("标准 " + SpecFields.Length + " 列："
                          + string.Join("、", SpecFields.Select(f => f.Name + "（" + f.TypeLabel + "）")));
            return sb.ToString();
        }
    }

    private static string TableLinkHelp() =>
        "表格地址形如 https://xxx.feishu.cn/base/QcnAbGF…?table=tbl6Hw… ：base/ 后面那段是 app_token，table= 后面那段是 table_id。"
        + "两段必须来自同一张多维表格；正式表、待校验表各点开自己的页签，分别复制带 table= 的完整地址粘进去。";

    private static string TablePermHelp() =>
        "打开那张多维表格 → 右上「···」→「更多」→「添加文档应用」→ 搜你的应用名 → 权限选「可编辑」→ 添加；"
        + "再到开发者后台「权限管理 → 开通权限」，给「应用身份」开 base:record:read、base:field:read（要写记录再开 base:record:create / base:record:update / base:field:update）。";

    private static string TypeName(int type) => type switch
    {
        1 => "多行文本",
        2 => "数字",
        3 => "单选",
        4 => "多选",
        5 => "日期",
        7 => "复选框",
        11 => "人员",
        13 => "电话",
        15 => "超链接",
        17 => "附件",
        18 => "单向关联",
        20 => "公式",
        _ => "type=" + type
    };

    private static string ClassifyTableError(int code, string error)
    {
        if (error.Contains("TableId", StringComparison.OrdinalIgnoreCase)) return "table";
        if (code is 1254005 or 1254004 or 1254000) return "table";
        if (error.Contains("NotFound", StringComparison.OrdinalIgnoreCase)
            || error.Contains("not found", StringComparison.OrdinalIgnoreCase)) return "table";
        if (error.Contains("网络请求失败")) return "net";
        if (IsPermissionCode(code) || code == 91403) return "perm";
        return "perm";
    }

    /// <summary>读一张表的列名、类型、状态选项，并与标准 12 列对齐。只读，不改表。</summary>
    private static async Task<DiagTable> ProbeTableAsync(string app, string tableId, string token, string[] stateOptions, string title)
    {
        var t = new DiagTable { Title = title, TableId = tableId };
        var (fieldsDoc, fieldErr) = await CallAsync(HttpMethod.Get, $"{Api}{app}/tables/{tableId}/fields?page_size=100", token, null);
        var fieldCode = _lastErrorCode;
        if (fieldsDoc == null)
        {
            var (recDoc, recErr) = await CallAsync(HttpMethod.Post, $"{Api}{app}/tables/{tableId}/records/search", token, "{\"page_size\":1}");
            var recCode = _lastErrorCode;
            if (recDoc == null)
            {
                t.Error = recErr;
                t.Kind = ClassifyTableError(recCode, recErr);
                return t;
            }
            recDoc.Dispose();
            t.Reachable = true;
            t.FieldsRead = false;
            t.Error = fieldErr;
            t.Kind = IsPermissionCode(fieldCode) ? "perm" : "";
            return t;
        }

        t.Reachable = true;
        t.FieldsRead = true;
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        var stateNames = new List<string>();
        var timeFormatter = "";
        try
        {
            if (fieldsDoc.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("items", out var items)
                && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var name = item.TryGetProperty("field_name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? "" : "";
                    if (name.Length == 0) continue;
                    var type = item.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.Number ? ty.GetInt32() : 0;
                    t.Names.Add(name);
                    types[name] = type;
                    if (name == FState
                        && item.TryGetProperty("property", out var prop)
                        && prop.ValueKind == JsonValueKind.Object
                        && prop.TryGetProperty("options", out var opts)
                        && opts.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var o in opts.EnumerateArray())
                            if (o.TryGetProperty("name", out var on) && on.ValueKind == JsonValueKind.String)
                                stateNames.Add(on.GetString() ?? "");
                    }
                    if (name == FTime
                        && item.TryGetProperty("property", out var tprop)
                        && tprop.ValueKind == JsonValueKind.Object
                        && tprop.TryGetProperty("date_formatter", out var dfmt) && dfmt.ValueKind == JsonValueKind.String)
                    {
                        timeFormatter = dfmt.GetString() ?? "";
                    }
                }
            }
        }
        finally
        {
            fieldsDoc.Dispose();
        }

        t.Columns = t.Names.Count;
        // 更新时间能不能看出「几点几分」，取决于这一列的显示格式（跟数据本身精度无关，数据一直是毫秒时间戳）
        if (!types.ContainsKey(FTime)) t.TimeNote = "";
        else if (timeFormatter.Length == 0) t.TimeNote = "读不到显示格式，不影响同步";
        else if (timeFormatter.Contains('H')) t.TimeNote = timeFormatter + "（到分钟，正常）";
        else t.TimeNote = "只显示到日（" + timeFormatter + "），同步时会自动补成 yyyy/MM/dd HH:mm";
        foreach (var spec in SpecFields)
        {
            if (!types.TryGetValue(spec.Name, out var actual)) t.Missing.Add(spec.Name);
            else if (actual != spec.Type) t.WrongType.Add(spec.Name + "（应为" + spec.TypeLabel + "，表里是" + TypeName(actual) + "）");
        }
        foreach (var name in t.Names)
            if (!SpecFields.Any(s => s.Name == name)) t.Extra.Add(name);

        if (stateNames.Count > 0)
        {
            var extra = stateNames.Where(x => !stateOptions.Contains(x)).ToList();
            var lack = stateOptions.Where(x => !stateNames.Contains(x)).ToList();
            if (extra.Count > 0) t.StateNotes.Add("多了用不到的选项：" + string.Join("、", extra));
            if (lack.Count > 0) t.StateNotes.Add("缺选项：" + string.Join("、", lack));
        }
        return t;
    }

    /// <summary>
    /// 「测试连接」的诊断：分密钥、表格地址/权限、两表字段四段查，全部只读不写。
    /// </summary>
    public static async Task<DiagReport> DiagnoseAsync(AppSettings settings)
    {
        var r = new DiagReport();
        var appId = settings.FeishuAppId.Trim();
        var secret = SecretBox.Unprotect(settings.FeishuAppSecret);
        var app = settings.FeishuBitableAppToken.Trim();
        var official = settings.FeishuBitableTableId.Trim();
        var pending = settings.FeishuBitablePendingTableId.Trim();

        // ① 密钥
        if (appId.Length == 0 || secret.Length == 0)
        {
            r.Kind = "secret";
            r.Headline = "连不上：密钥没填全";
            r.Verdict = "请检验密钥：" + (appId.Length == 0 ? "App ID 是空的。" : "App Secret 是空的。");
            r.Advice = "开发者后台 → 你的自建应用 →「凭证与基础信息」里复制 App ID 和 App Secret，两个都填上后点「保存」。";
            r.Steps.Add(new DiagStep
            {
                Ok = false,
                Title = "① 应用密钥",
                Detail = appId.Length == 0 ? "App ID 为空" : "App Secret 为空",
                Badge = "请检验密钥"
            });
            return r;
        }

        var (token, tokenErr) = await EnsureTokenAsync(settings);
        if (token.Length == 0)
        {
            // 密钥本身对了、只是这张表读不了：EnsureTokenAsync 会把「table_id 不对」也吞成同一条失败，
            // 这里靠飞书回来的关键字把它分到「表格链接不对」，别让用户去反复改密钥。
            var looksLikeTable = tokenErr.Contains("WrongTableId", StringComparison.OrdinalIgnoreCase)
                                 || tokenErr.Contains("TableId", StringComparison.OrdinalIgnoreCase)
                                 || tokenErr.Contains("table_id 不对");
            if (looksLikeTable)
            {
                r.Kind = "table";
                r.Headline = "连不上：表格地址不对";
                r.Verdict = "表格链接不对。" + tokenErr;
                r.Advice = TableLinkHelp();
                r.Steps.Add(new DiagStep
                {
                    Ok = true,
                    Title = "① 应用密钥",
                    Detail = "密钥能用（飞书认得这个应用），问题出在表格地址",
                    Badge = "通过"
                });
                r.Steps.Add(new DiagStep
                {
                    Ok = false,
                    Title = "② 正式表",
                    Detail = tokenErr,
                    Badge = "表格链接不对"
                });
                return r;
            }

            r.Kind = "secret";
            r.Headline = "连不上：密钥验证不通过";
            r.Verdict = "请检验密钥。" + tokenErr;
            r.Advice = "核对这两个值是否来自同一个自建应用、有没有写反或多复制空格；再看应用是否被停用。";
            r.Steps.Add(new DiagStep { Ok = false, Title = "① 应用密钥", Detail = tokenErr, Badge = "请检验密钥" });
            return r;
        }
        r.TokenKind = LastTokenKind;
        r.Steps.Add(new DiagStep
        {
            Ok = true,
            Title = "① 应用密钥",
            Detail = "已换到授权：" + (LastTokenKind.Length > 0 ? LastTokenKind : "应用身份"),
            Badge = "通过"
        });

        // ② 表格地址
        if (app.Length == 0 || official.Length == 0)
        {
            r.Kind = "table";
            r.Headline = "连不上：表格地址没填";
            r.Verdict = "表格链接不对：还缺 " + (app.Length == 0 ? "app_token" : "正式表 table_id") + "。";
            r.Advice = TableLinkHelp();
            r.Steps.Add(new DiagStep
            {
                Ok = false,
                Title = "② 表格地址",
                Detail = app.Length == 0 ? "app_token 为空" : "正式表 table_id 为空",
                Badge = "表格链接不对"
            });
            return r;
        }

        // ③ 正式表
        var off = await ProbeTableAsync(app, official, token, OfficialStates, "正式表");
        r.Tables.Add(off);
        r.Steps.Add(new DiagStep
        {
            Ok = off.Reachable,
            Title = "② 正式表",
            Detail = off.Reachable
                ? "读到了" + (off.FieldsRead ? " " + off.Columns + " 列" : "记录（字段列表读不到）")
                : off.Error,
            Badge = off.Reachable ? "通过" : off.Kind == "table" ? "表格链接不对" : off.Kind == "net" ? "网络不通" : "表格权限不够"
        });
        if (!off.Reachable)
        {
            r.Kind = off.Kind;
            r.Headline = off.Kind == "table" ? "连不上：正式表地址不对"
                : off.Kind == "net" ? "连不上：网络请求失败"
                : "连不上：应用读不了正式表";
            r.Verdict = off.Kind == "table"
                ? "表格链接不对：这个 table_id 不在当前 app_token 对应的多维表格里（飞书回报：" + off.Error + "）。"
                : off.Kind == "net"
                    ? "网络不通：" + off.Error
                    : "表格权限不够：应用还没被加进这张多维表格，或应用身份缺权限点（飞书回报：" + off.Error + "）。";
            r.Advice = off.Kind == "table" ? TableLinkHelp() : TablePermHelp();
            return r;
        }

        // ③ 待校验表（v1.2.57 起没有这张表，单表模式不再列出这一步）
        DiagTable? pen = null;
        if (settings.FeishuSingleTable)
        {
            // 什么都不加：测试连接只报 ① 密钥 → ② 正式表 → ③ 字段核对
        }
        else if (pending.Length == 0)
        {
            r.Steps.Add(new DiagStep
            {
                Ok = false,
                Title = "③ 待校验表",
                Detail = "没填待校验表 table_id：新卡就没地方上传，只能下拉正式表",
                Badge = "没填"
            });
        }
        else
        {
            pen = await ProbeTableAsync(app, pending, token, PendingStates, "待校验表");
            r.Tables.Add(pen);
            r.Steps.Add(new DiagStep
            {
                Ok = pen.Reachable,
                Title = "③ 待校验表",
                Detail = pen.Reachable
                    ? "读到了" + (pen.FieldsRead ? " " + pen.Columns + " 列" : "记录（字段列表读不到）")
                    : pen.Error,
                Badge = pen.Reachable ? "通过" : pen.Kind == "table" ? "表格链接不对" : pen.Kind == "net" ? "网络不通" : "表格权限不够"
            });
            if (!pen.Reachable)
            {
                r.Kind = pen.Kind;
                r.Headline = pen.Kind == "table" ? "连不上：待校验表地址不对"
                    : pen.Kind == "net" ? "连不上：网络请求失败"
                    : "连不上：应用读不了待校验表";
                r.Verdict = pen.Kind == "table"
                    ? "表格链接不对：待校验表的 table_id 不属于这个 app_token（飞书回报：" + pen.Error + "）。"
                    : pen.Kind == "net"
                        ? "网络不通：" + pen.Error
                        : "表格权限不够：应用读不了待校验表（飞书回报：" + pen.Error + "）。";
                r.Advice = pen.Kind == "table" ? TableLinkHelp() : TablePermHelp();
                return r;
            }
        }

        // ⑤ 字段核对
        var unreadable = r.Tables.Where(t => !t.FieldsRead).ToList();
        var missing = new List<string>();
        var wrong = new List<string>();
        foreach (var t in r.Tables.Where(x => x.FieldsRead))
        {
            foreach (var m in t.Missing)
                if (!missing.Contains(m)) missing.Add(m);
            foreach (var w in t.WrongType)
                if (!wrong.Contains(w)) wrong.Add(w);
        }

        if (unreadable.Count > 0)
        {
            r.Kind = "perm";
            r.Headline = "能连上，但没法核对字段";
            r.Verdict = "读不到字段列表（" + unreadable[0].Error + "）：应用身份缺 base:field:read，或应用在表里不是「可编辑」。";
            r.Advice = TablePermHelp();
            r.Steps.Add(new DiagStep
            {
                Ok = false,
                Title = "③ 字段核对",
                Detail = "读不到字段列表：" + unreadable[0].Error,
                Badge = "缺 base:field:read"
            });
            return r;
        }

        if (pen != null && off.FieldsRead && pen.FieldsRead)
        {
            foreach (var n in off.Names.Where(n => !pen.Names.Contains(n)))
                r.CrossNotes.Add("「" + n + "」正式表有、待校验表没有");
            foreach (var n in pen.Names.Where(n => !off.Names.Contains(n)))
                r.CrossNotes.Add("「" + n + "」待校验表有、正式表没有");
            if (r.CrossNotes.Count == 0)
                r.CrossNotes.Add("两张表的列名一致（" + pen.Columns + " 列），上传后人工校验搬行不会丢字段");
        }

        if (missing.Count > 0 || wrong.Count > 0)
        {
            r.Kind = "fields";
            r.Ok = true;
            r.Headline = settings.FeishuSingleTable ? "能连上，但正式表的列不齐" : "能连上，但两张表的列不齐";
            var bits = new List<string>();
            if (missing.Count > 0)
                bits.Add("缺 " + string.Join("、", missing.Select(m =>
                    m + "（" + SpecFields.First(s => s.Name == m).TypeLabel + "）")));
            if (wrong.Count > 0) bits.Add("类型不对 " + string.Join("、", wrong));
            r.Verdict = "字段问题：" + string.Join("；", bits) + "。";
            r.Advice = "应用身份没有「建列」权限，列只能在飞书界面手动加：打开表格 → 最右边「+」→ 字段名照抄、类型按下面的清单选，"
                       + (settings.FeishuSingleTable ? "正式表要加。" : "两张表都要加。")
                       + "非关键列（如「作者」）缺了不阻断上传——速卡会自动去掉这列重试，但那个信息就写不进去；"
                       + "关键列（标题、正文、卡片码、更新时间）缺了同步会缺内容。";
            r.Steps.Add(new DiagStep
            {
                Ok = false,
                Title = "③ 字段核对",
                Detail = bits.Count > 0 ? string.Join("；", bits) : "",
                Badge = "列不齐"
            });
            return r;
        }

        r.Ok = true;
        r.Headline = settings.FeishuSingleTable ? "连接正常，正式表的字段都齐" : "连接正常，两张表的字段都齐";
        r.Verdict = "";
        r.Advice = "";
        r.Steps.Add(new DiagStep
        {
            Ok = true,
            Title = "③ 字段核对",
            Detail = "标准 " + SpecFields.Length + " 列都在，类型也对"
                     + (r.Tables.Count > 1 ? "；两张表列名一致" : ""),
            Badge = "通过"
        });
        return r;
    }

    public static (string AppToken, string TableId) ParseLink(string link)
    {
        var text = (link ?? "").Trim();
        if (text.Length == 0) return ("", "");
        var app = "";
        var table = "";
        try
        {
            var uri = new Uri(text);
            var segs = uri.AbsolutePath.Trim('/').Split('/');
            if (segs.Length >= 2 && segs[0] == "base") app = segs[1];
            foreach (var q in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = q.Split('=', 2);
                if (kv.Length == 2 && kv[0] == "table") table = Uri.UnescapeDataString(kv[1]);
            }
        }
        catch { /* 不是链接就当纯 token 处理 */ }
        return (app, table);
    }
}














