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

        // 截图多半是 BMP/超大 PNG，先压成 JPEG 再传：8 MB → 几百 KB，传得快、也不容易顶到 20 MB 上限
        var uploadPath = CompressForUpload(localPath, out var temp);
        try
        {
            // 压成 JPEG 之后文件名也跟着换扩展名，否则飞书按 .bmp 认类型，预览会当损坏图片
            var displayName = temp.Length > 0
                ? Path.GetFileNameWithoutExtension(localPath) + ".jpg"
                : Path.GetFileName(localPath);
            return await UploadPreparedAsync(appToken, token, uploadPath, displayName);
        }
        finally
        {
            if (temp.Length > 0) { try { File.Delete(temp); } catch { /* 临时文件留到系统清理 */ } }
        }
    }

    private static async Task<(string Token, string Error)> UploadPreparedAsync(string appToken, string token, string uploadPath, string displayName)
    {
        var info = new FileInfo(uploadPath);
        if (info.Length > MaxBytes) return ("", $"图片超过 20 MB，飞书不收：{displayName}");

        LoadCache();
        var key = HashKey(uploadPath);
        if (key.Length > 0 && TokenCache.TryGetValue(key, out var cached) && cached.Length > 0)
            return (cached, "");

        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(SafeName(displayName)), "file_name");
            form.Add(new StringContent("bitable_image"), "parent_type");
            form.Add(new StringContent(appToken), "parent_node");
            form.Add(new StringContent(info.Length.ToString()), "size");
            var bytes = await File.ReadAllBytesAsync(uploadPath);
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(GuessMime(uploadPath));
            form.Add(file, "file", SafeName(displayName));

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

    /// <summary>
    /// 上传前处理：20 MB 限制内优先保留原文件，BMP/TIFF 转无损 PNG。
    /// 只有文件超过飞书单图 20 MB 限制（或无损转换后仍超限）才转 JPEG、再逐步缩小，
    /// 避免文字截图和细线条图在日常上传中被反复压糊。temp 非空表示传完要删的临时文件。
    /// </summary>
    public static string CompressForUpload(string path, out string temp)
    {
        temp = "";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return path;
            var ext = info.Extension.ToLowerInvariant();
            var needsContainer = ext is ".bmp" or ".tif" or ".tiff";
            if (!needsContainer && info.Length < MaxBytes) return path;

            using var source = new System.Drawing.Bitmap(path);
            // BMP/TIFF 先走同尺寸无损 PNG；通常体积已经远小于原图，且不影响任何像素。
            if (needsContainer)
            {
                var lossless = SaveScaled(source, 1.0, null);
                if (new FileInfo(lossless).Length < MaxBytes)
                {
                    temp = lossless;
                    return lossless;
                }
                try { File.Delete(lossless); } catch { }
            }

            // 超限才降级：先保留原尺寸转 JPEG，仍超限才逐级缩小，优先保住分辨率。
            double[] scales = { 1.0, 0.85, 0.70, 0.55, 0.42, 0.32, 0.24 };
            var bestSize = long.MaxValue;
            for (var i = 0; i < scales.Length; i++)
            {
                var quality = i < 3 ? 90L : 85L;
                var candidate = SaveScaled(source, scales[i], quality);
                var size = new FileInfo(candidate).Length;
                if (size < MaxBytes)
                {
                    if (temp.Length > 0 && temp != candidate)
                    {
                        try { File.Delete(temp); } catch { }
                    }
                    temp = candidate;
                    return candidate;
                }
                if (size < bestSize)
                {
                    if (temp.Length > 0)
                    {
                        try { File.Delete(temp); } catch { }
                    }
                    temp = candidate;
                    bestSize = size;
                }
                else
                {
                    try { File.Delete(candidate); } catch { }
                }
            }

            // 所有降级方案仍超限：交回 UploadPrepared 给出明确的 20 MB 错误，不上传残次图。
            if (temp.Length > 0) { try { File.Delete(temp); } catch { } }
            temp = "";
            return path;
        }
        catch
        {
            if (temp.Length > 0) { try { File.Delete(temp); } catch { } }
            temp = "";
            return path;
        }
    }

    /// <summary>quality 为空时写无损 PNG，否则写 JPEG。只创建 chatsnippet-upload 下的临时文件。</summary>
    private static string SaveScaled(System.Drawing.Bitmap source, double scale, long? quality)
    {
        var w = Math.Max(1, (int)Math.Round(source.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var canvas = new System.Drawing.Bitmap(w, h);
        using (var g = System.Drawing.Graphics.FromImage(canvas))
        {
            g.Clear(System.Drawing.Color.White);
            g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(source, 0, 0, w, h);
        }

        var dir = Path.Combine(Path.GetTempPath(), "chatsnippet-upload");
        Directory.CreateDirectory(dir);
        var isPng = quality == null;
        var output = Path.Combine(dir, "up_" + Guid.NewGuid().ToString("N") + (isPng ? ".png" : ".jpg"));
        if (isPng)
        {
            canvas.Save(output, System.Drawing.Imaging.ImageFormat.Png);
            return output;
        }

        var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        if (codec != null)
        {
            using var ps = new System.Drawing.Imaging.EncoderParameters(1);
            ps.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality ?? 85L);
            canvas.Save(output, codec, ps);
        }
        else canvas.Save(output, System.Drawing.Imaging.ImageFormat.Jpeg);
        return output;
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
            // 原文件能装进正文就原样内嵌，不再先走 JPEG；小截图、透明 PNG 都保留原始像素。
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var mime = ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                _ => ""
            };
            var info = new FileInfo(path);
            if (mime.Length > 0 && info.Length <= Math.Max(0, budgetChars - 64) * 3L / 4L)
            {
                var raw = File.ReadAllBytes(path);
                var original = $"data:{mime};base64,{Convert.ToBase64String(raw)}";
                if (original.Length <= budgetChars) return original;
            }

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

    /// <summary>
    /// 把飞书附件（预签名地址）或 data URL 下载/还原到本地 assets，返回本地路径。
    /// v1.2.56 起带缓存：传 cacheKey（附件的 file_token）时按 key 定名，本地已有同 key 的文件直接复用，不发请求、不重复落盘；
    /// data URL 没有 key，就按内容哈希定名。
    /// </summary>
    public static async Task<(string Path, string Error)> DownloadAsync(string url, string assetsDir, string preferredName, string cacheKey = "")
    {
        if (string.IsNullOrWhiteSpace(url)) return ("", "没有下载地址");
        try
        {
            Directory.CreateDirectory(assetsDir);
            byte[] bytes;
            var isData = url.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
            if (isData)
            {
                var comma = url.IndexOf(',');
                if (comma < 0) return ("", "内嵌图片格式不对");
                var meta = url.Substring(5, comma - 5);
                if (!meta.Contains("base64", StringComparison.OrdinalIgnoreCase)) return ("", "内嵌图片不是 base64");
                bytes = Convert.FromBase64String(url[(comma + 1)..]);
            }
            else
            {
                // 有 key 且本地已缓存：直接命中，连请求都不发
                var cached = CacheHit(assetsDir, cacheKey, preferredName);
                if (cached.Length > 0) return (cached, "");
                using var response = await Http.GetAsync(url);
                if (!response.IsSuccessStatusCode) return ("", $"下载失败：{(int)response.StatusCode}");
                bytes = await response.Content.ReadAsByteArrayAsync();
            }
            if (bytes.Length == 0) return ("", "下载到的是空文件");

            var name = SafeName(preferredName);
            if (name.Length == 0) name = "feishu-img";
            var ext = Path.GetExtension(name);
            if (ext.Length == 0) ext = ".png";

            if (isData && cacheKey.Length == 0)
                cacheKey = "inline" + Convert.ToHexString(SHA256.HashData(bytes), 0, 4).ToLowerInvariant();

            string target;
            if (cacheKey.Length > 0)
            {
                var hit = CacheHit(assetsDir, cacheKey, name);
                if (hit.Length > 0) return (hit, "");
                target = Path.Combine(assetsDir, CacheFileName(cacheKey, ext));
            }
            else
            {
                var stem = Path.GetFileNameWithoutExtension(name);
                if (stem.Length > 60) stem = stem[..60];
                target = Path.Combine(assetsDir, $"{stem}_{DateTime.Now:yyyyMMddHHmmssfff}{ext}");
            }
            await File.WriteAllBytesAsync(target, bytes);
            return (target, "");
        }
        catch (Exception ex)
        {
            return ("", "下载图片出错：" + ex.Message);
        }
    }

    /// <summary>缓存文件名：feishu-&lt;key&gt;&lt;扩展名&gt;，同一张图永远同一个名字</summary>
    private static string CacheFileName(string cacheKey, string ext)
    {
        var key = SafeName(cacheKey);
        if (key.Length > 80) key = key[..80];
        return "feishu-" + key + ext;
    }

    /// <summary>缓存命中：同名文件已存在且非空就复用</summary>
    private static string CacheHit(string assetsDir, string cacheKey, string preferredName)
    {
        if (cacheKey.Length == 0) return "";
        var ext = Path.GetExtension(preferredName);
        if (ext.Length == 0) ext = ".png";
        var path = Path.Combine(assetsDir, CacheFileName(cacheKey, ext));
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 0) return path;
        }
        catch { /* 读不到当没缓存 */ }
        return "";
    }

    /// <summary>
    /// 清理 assets 目录里已经没人引用的图片（同步把旧的时间戳命名副本换成缓存命名后会留一堆）。
    /// keep：所有卡片正文/富文本里还在用的文件名。
    /// </summary>
    public static (int Deleted, long FreedBytes) CleanupAssets(string assetsDir, HashSet<string> keep)
    {
        var deleted = 0;
        long freed = 0;
        try
        {
            if (!Directory.Exists(assetsDir)) return (0, 0);
            foreach (var fi in new DirectoryInfo(assetsDir).EnumerateFiles())
            {
                // 只清速卡自己下的图，别碰用户自己放进去的东西
                var mine = fi.Name.StartsWith("feishu-", StringComparison.OrdinalIgnoreCase)
                           || fi.Name.StartsWith("inline", StringComparison.OrdinalIgnoreCase);
                if (!mine || keep.Contains(fi.Name)) continue;
                try
                {
                    var len = fi.Length;
                    fi.Delete();
                    deleted++;
                    freed += len;
                }
                catch { /* 被占用就下次再清 */ }
            }
        }
        catch { /* 清理失败不影响同步 */ }
        return (deleted, freed);
    }
}
