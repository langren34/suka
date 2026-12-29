using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatSnippet.Services;

/// <summary>
/// 飞书素材通道：把卡片里的图片传到多维表格的附件字段，或者把飞书附件拉回本地。
/// 上传点固定 bitable_image / parent_node=app_token，单张 ≤ 20 MB，5 QPS。
/// 已经传过的同一张图按「内容哈希」复用 file_token，不重复上传。
/// </summary>
public static class FeishuMedia
{
    private const string UploadUrl = "https://open.feishu.cn/open-apis/drive/v1/medias/upload_all";
    private const long MaxBytes = 20L * 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>本地缓存：内容哈希 → file_token，避免每次上传都重传图片</summary>
    private static readonly Dictionary<string, string> TokenCache = new(StringComparer.Ordinal);
    private static bool _cacheLoaded;

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "feishu-media.json");

    private static void LoadCache()
    {
        if (_cacheLoaded) return;
        _cacheLoaded = true;
        try
        {
            if (!File.Exists(CachePath)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CachePath));
            if (map == null) return;
            foreach (var kv in map) TokenCache[kv.Key] = kv.Value;
        }
        catch { /* 缓存坏了就当没有，重新传一遍 */ }
    }

    private static void SaveCache()
    {
        try
        {
            File.WriteAllText(CachePath, JsonSerializer.Serialize(TokenCache, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 写不进去不影响本次上传 */ }
    }

    /// <summary>按内容取哈希键：同一张图不管改没改名都只传一次</summary>
    private static string HashKey(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch { return ""; }
    }

    /// <summary>上传本地图片到多维表格上传点，返回 file_token</summary>
    public static async Task<(string Token, string Error)> UploadImageAsync(string appToken, string token, string localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            return ("", "图片文件不存在：" + localPath);

        var info = new FileInfo(localPath);
        if (info.Length > MaxBytes) return ("", $"图片超过 20 MB，飞书不收：{info.Name}");

        LoadCache();
        var key = HashKey(localPath);
        if (key.Length > 0 && TokenCache.TryGetValue(key, out var cached) && cached.Length > 0)
            return (cached, "");

        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(SafeName(info.Name)), "file_name");
            form.Add(new StringContent("bitable_image"), "parent_type");
            form.Add(new StringContent(appToken), "parent_node");
            form.Add(new StringContent(info.Length.ToString()), "size");
            var bytes = await File.ReadAllBytesAsync(localPath);
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(GuessMime(info.Name));
            form.Add(file, "file", SafeName(info.Name));

            using var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl) { Content = form };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1;
            if (code != 0)
            {
                var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "";
                if (code == 99991679 || (msg ?? "").Contains("permission", StringComparison.OrdinalIgnoreCase))
                    return ("", "没有上传素材的权限，请到设置 → 连接器里重新授权一次（会多申请「上传图片和附件」这一项）");
                return ("", $"上传图片失败：{code} {msg}");
            }
            var fileToken = doc.RootElement.GetProperty("data").GetProperty("file_token").GetString() ?? "";
            if (fileToken.Length == 0) return ("", "上传图片没有返回 file_token");
            if (key.Length > 0)
            {
                TokenCache[key] = fileToken;
                SaveCache();
            }
            return (fileToken, "");
        }
        catch (Exception ex)
        {
            return ("", "上传图片出错：" + ex.Message);
        }
    }

    private static string SafeName(string name)
    {
        var text = name;
        foreach (var ch in Path.GetInvalidFileNameChars()) text = text.Replace(ch, '_');
        return text.Length > 200 ? text[^200..] : text;
    }

    private static string GuessMime(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream"
        };
    }

    /// <summary>
    /// 没有上传素材权限时的退路：把图片压成 data URL 内嵌进正文 JSON。
    /// 正文单元格上限约 10 万字符，所以按预算逐级缩图，直到装得下；装不下返回空串。
    /// </summary>
    public static string ToInlineDataUrl(string path, int budgetChars)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || budgetChars < 2000) return "";
        try
        {
            using var source = new System.Drawing.Bitmap(path);
            var scale = 1.0;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var w = Math.Max(64, (int)(source.Width * scale));
                var h = Math.Max(64, (int)(source.Height * scale));
                using var canvas = new System.Drawing.Bitmap(w, h);
                using (var g = System.Drawing.Graphics.FromImage(canvas))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source, 0, 0, w, h);
                }
                using var ms = new MemoryStream();
                var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
                    .FirstOrDefault(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                if (codec != null)
                {
                    using var ps = new System.Drawing.Imaging.EncoderParameters(1);
                    ps.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                    canvas.Save(ms, codec, ps);
                }
                else
                {
                    canvas.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
                }
                var base64 = Convert.ToBase64String(ms.ToArray());
                if (base64.Length + 30 <= budgetChars)
                    return "data:image/jpeg;base64," + base64;
                scale *= 0.75;
            }
        }
        catch { /* 压缩失败就当作内嵌不了 */ }
        return "";
    }

    /// <summary>
    /// 附件字段给的 tmp_url 不是一个能直接 GET 的直链，而是「批量取临时下载地址」这个接口
    /// （`.../drive/v1/medias/batch_get_tmp_download_url?file_tokens=...`），必须带上 user_access_token 调一次，
    /// 才能换出真正可下载的预签名地址。已经拿到直链的（http 且不含 batch_get_tmp_download_url）原样返回。
    /// </summary>
    public static async Task<(string Url, string Error)> ResolveDownloadUrlAsync(string url, string token)
    {
        if (string.IsNullOrWhiteSpace(url)) return ("", "没有下载地址");
        if (!url.Contains("batch_get_tmp_download_url", StringComparison.OrdinalIgnoreCase)) return (url, "");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1;
            if (code != 0)
            {
                var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "";
                if (code == 99991679 || (msg ?? "").Contains("permission", StringComparison.OrdinalIgnoreCase))
                    return ("", "没有下载素材的权限，请到设置 → 连接器里重新授权一次（会多申请「下载图片和附件」这一项）");
                return ("", $"取临时下载地址失败：{code} {msg}");
            }
            if (!doc.RootElement.TryGetProperty("data", out var data)) return ("", "取临时下载地址失败：返回里没有 data");
            if (data.TryGetProperty("tmp_download_urls", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("tmp_download_url", out var u) && u.ValueKind == JsonValueKind.String)
                    {
                        var direct = u.GetString() ?? "";
                        if (direct.Length > 0) return (direct, "");
                    }
                }
            }
            return ("", "取临时下载地址失败：返回里没有 tmp_download_url");
        }
        catch (Exception ex)
        {
            return ("", "取临时下载地址出错：" + ex.Message);
        }
    }

    /// <summary>把飞书附件（预签名地址）或 data URL 下载/还原到本地 assets，返回本地路径</summary>
    public static async Task<(string Path, string Error)> DownloadAsync(string url, string assetsDir, string preferredName)
    {
        if (string.IsNullOrWhiteSpace(url)) return ("", "没有下载地址");
        try
        {
            Directory.CreateDirectory(assetsDir);
            byte[] bytes;
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = url.IndexOf(',');
                if (comma < 0) return ("", "内嵌图片格式不对");
                var meta = url.Substring(5, comma - 5);
                if (!meta.Contains("base64", StringComparison.OrdinalIgnoreCase)) return ("", "内嵌图片不是 base64");
                bytes = Convert.FromBase64String(url[(comma + 1)..]);
            }
            else
            {
                using var response = await Http.GetAsync(url);
                if (!response.IsSuccessStatusCode) return ("", $"下载失败：{(int)response.StatusCode}");
                bytes = await response.Content.ReadAsByteArrayAsync();
            }
            if (bytes.Length == 0) return ("", "下载到的是空文件");

            var name = SafeName(preferredName);
            if (name.Length == 0) name = "feishu-img";
            var ext = Path.GetExtension(name);
            if (ext.Length == 0) ext = ".png";
            var stem = Path.GetFileNameWithoutExtension(name);
            if (stem.Length > 60) stem = stem[..60];
            var target = Path.Combine(assetsDir, $"{stem}_{DateTime.Now:yyyyMMddHHmmssfff}{ext}");
            await File.WriteAllBytesAsync(target, bytes);
            return (target, "");
        }
        catch (Exception ex)
        {
            return ("", "下载图片出错：" + ex.Message);
        }
    }
}
