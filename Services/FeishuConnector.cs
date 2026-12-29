using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ChatSnippet.Services;

/// <summary>
/// 飞书应用身份：只走自建应用凭证（App ID / App Secret）换 tenant_access_token 调开放接口。
/// v1.2.47 起不再包含 OAuth 授权码（没有扫码、没有回调地址、没有用户令牌）。
/// </summary>
public static class FeishuConnector
{
    public const string DeveloperUrl = "https://open.feishu.cn/app";
    public const string TenantTokenUrl = "https://open.feishu.cn/open-apis/auth/v3/tenant_access_token/internal";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public sealed class TokenResult
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public int ExpiresIn { get; set; }
        public string Scope { get; set; } = "";
        public string Error { get; set; } = "";
        public bool Ok => Error.Length == 0 && AccessToken.Length > 0;
    }

    /// <summary>
    /// 取应用身份 token（tenant_access_token）：只要配了 App ID / App Secret 就能拿。
    /// 前提是这个应用被加进了多维表格的协作者（权限给「可编辑」）。
    /// </summary>
    public static async Task<TokenResult> TenantTokenAsync(string appId, string appSecret)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["app_id"] = (appId ?? "").Trim(),
                ["app_secret"] = (appSecret ?? "").Trim()
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(TenantTokenUrl, content);
            var body = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() != 0)
                return new TokenResult { Error = $"{(int)response.StatusCode} {Str(root, "msg")}".Trim() };
            var token = Str(root, "tenant_access_token");
            var expires = root.TryGetProperty("expire", out var exp) && exp.ValueKind == JsonValueKind.Number
                ? exp.GetInt32() : 0;
            return new TokenResult
            {
                AccessToken = token,
                ExpiresIn = expires,
                Error = token.Length == 0 ? "响应里没有 tenant_access_token" : ""
            };
        }
        catch (Exception ex)
        {
            return new TokenResult { Error = "获取应用身份 token 失败：" + ex.Message };
        }
    }

    private static string Str(JsonElement node, string name)
        => node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}
