using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace ChatSnippet.Services;

/// <summary>
/// 外置识别模型：两套可选（标准 mobile / 高精度 server），各自独立目录、独立清单与 SHA-256。
/// 模型不进安装包，默认下载到 %APPDATA%\ChatSnippet\models\&lt;目录名&gt;；
/// 主源 ModelScope，备源 HuggingFace，下完逐个校验。
/// </summary>
public static class OcrModels
{
    public const string MobileId = "mobile";
    public const string ServerId = "server";

    public sealed record ModelFile(string Name, long Size, string Sha256, string[] Urls);

    public sealed record Profile(string Id, string Title, string Engine, string DirName, string Note, ModelFile[] Files)
    {
        public long TotalBytes => Files.Sum(f => f.Size);
        public string SizeText => $"{TotalBytes / 1024.0 / 1024.0:F1} MB";
        public string Dir => Path.Combine(RootDir, DirName);
    }

    private const string MsBase = "https://modelscope.cn/models/RapidAI/RapidOCR/resolve/master/";
    private const string HfBase = "https://huggingface.co/pitapo/rapidocr/resolve/main/";

    private static readonly ModelFile[] DictFiles =
    {
        new("dict.txt", 74_012, "d1979e9f794c464c0d2e0b70a7fe14dd978e9dc644c0e71f14158cdf8342af1b",
            new[]
            {
                MsBase + "paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile/ppocrv5_dict.txt",
                HfBase + "paddle/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile_infer/ppocrv5_dict.txt"
            })
    };

    /// <summary>标准模型：PP-OCRv5 mobile，20.5 MB，单图约 0.6 秒</summary>
    public static readonly Profile Mobile = new(
        MobileId,
        "标准模型",
        "PP-OCRv5 mobile",
        "ppocrv5",
        "20.5 MB · 单图约 0.6 秒，识别时内存多占 50 MB 左右；日常截图、单据、聊天记录够用",
        new[]
        {
            new ModelFile("det.onnx", 4_819_576, "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae",
                new[]
                {
                    MsBase + "onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx",
                    HfBase + "onnx/PP-OCRv5/det/ch_PP-OCRv5_mobile_det.onnx"
                }),
            new ModelFile("rec.onnx", 16_631_306, "5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5",
                new[]
                {
                    MsBase + "onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx",
                    HfBase + "onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile_infer.onnx"
                }),
            DictFiles[0]
        });

    /// <summary>高精度模型：PP-OCRv5 server，164.8 MB，单图约 3.5 秒、峰值内存约 1.4 GB</summary>
    public static readonly Profile Server = new(
        ServerId,
        "高精度模型",
        "PP-OCRv5 server",
        "ppocrv5-server",
        "164.8 MB · 单图约 3.5 秒（约为标准模型 5.7 倍），识别时内存多占约 200 MB、峰值可达 1.4 GB；只在正文很密、字很小的截图上更准",
        new[]
        {
            new ModelFile("det.onnx", 88_118_768, "0f8846b1d4bba223a2a2f9d9b44022fbc22cc019051a602b41a7fda9667e4cad",
                new[]
                {
                    MsBase + "onnx/PP-OCRv5/det/ch_PP-OCRv5_det_server.onnx",
                    HfBase + "onnx/PP-OCRv5/det/ch_PP-OCRv5_server_det.onnx"
                }),
            new ModelFile("rec.onnx", 84_577_022, "e09385400eaaaef34ceff54aeb7c4f0f1fe014c27fa8b9905d4709b65746562a",
                new[]
                {
                    MsBase + "onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_server.onnx",
                    HfBase + "onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_server_infer.onnx"
                }),
            DictFiles[0]
        });

    public static IReadOnlyList<Profile> All { get; } = new[] { Mobile, Server };

    public static Profile ById(string? id) => All.FirstOrDefault(p => p.Id == id) ?? Mobile;

    private static Profile _active = Mobile;

    /// <summary>当前使用的模型（设置在启动时恢复，切换时更新）</summary>
    public static Profile Active => _active;

    /// <summary>引擎指纹：换模型后已识别过的图片会重新识别一次。
    /// 标准模型沿用 1.1.17 的代号（升级不触发整库重扫），高精度模型单独一段。</summary>
    public static string ActiveKey => _active.Id == MobileId ? "ppocrv5" : "ppocrv5-" + _active.Id;

    public static void SetActive(string? id) => _active = ById(id);

    public static void SetActive(Profile profile) => _active = profile;

    private static string RootDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatSnippet", "models");

    /// <summary>诊断用：设置 CHATSNIPPET_OCR_MODELS 可临时指向另一套模型目录（只校验存在，不校验大小）</summary>
    private static readonly string? CustomDir =
        Environment.GetEnvironmentVariable("CHATSNIPPET_OCR_MODELS") is { Length: > 0 } custom ? custom : null;

    public static string Dir => CustomDir ?? _active.Dir;

    public static string PathOf(Profile profile, ModelFile file) =>
        Path.Combine(CustomDir ?? profile.Dir, file.Name);

    public static string PathOf(ModelFile file) => PathOf(_active, file);

    public static string DetPath => PathOf(_active.Files[0]);
    public static string RecPath => PathOf(_active.Files[1]);
    public static string DictPath => PathOf(_active.Files[2]);

    /// <summary>该套模型三个文件都在（下载时已校验哈希，这里只比大小）</summary>
    public static bool IsReady(Profile profile)
    {
        foreach (var file in profile.Files)
        {
            var path = PathOf(profile, file);
            if (!File.Exists(path)) return false;
            if (CustomDir == null && new FileInfo(path).Length != file.Size) return false;
        }
        return true;
    }

    public static bool ActiveReady => IsReady(_active);

    /// <summary>下载进度：当前文件、已下载字节、总字节</summary>
    public sealed record Progress(string FileName, long Done, long Total, int Percent);

    /// <summary>
    /// 下载指定模型。单个文件按主源→备源依次尝试；任一步失败返回 false 与原因。
    /// </summary>
    public static async Task<(bool Ok, string Message)> DownloadAsync(
        Profile profile, IProgress<Progress>? progress, CancellationToken token)
    {
        var dir = CustomDir ?? profile.Dir;
        Directory.CreateDirectory(dir);
        var total = profile.TotalBytes;
        var doneBefore = 0L;

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ChatSnippet/1.1.18");

        foreach (var file in profile.Files)
        {
            var target = Path.Combine(dir, file.Name);
            if (File.Exists(target) && new FileInfo(target).Length == file.Size &&
                await HashMatchesAsync(target, file.Sha256, token).ConfigureAwait(false))
            {
                doneBefore += file.Size;
                progress?.Report(new Progress(file.Name, doneBefore, total, (int)(doneBefore * 100 / total)));
                continue;
            }

            var ok = false;
            var lastError = "";
            foreach (var url in file.Urls)
            {
                var tmp = target + ".part";
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                        .ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        lastError = $"HTTP {(int)resp.StatusCode}";
                        continue;
                    }

                    var baseDone = doneBefore;
                    await using (var src = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                    await using (var dst = File.Create(tmp))
                    {
                        var buffer = new byte[81920];
                        var written = 0L;
                        int read;
                        while ((read = await src.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                            written += read;
                            var overall = baseDone + Math.Min(written, file.Size);
                            progress?.Report(new Progress(file.Name, overall, total,
                                (int)Math.Min(99, overall * 100 / total)));
                        }
                    }

                    if (new FileInfo(tmp).Length != file.Size)
                    {
                        lastError = $"大小不符（{new FileInfo(tmp).Length}，应为 {file.Size}）";
                        File.Delete(tmp);
                        continue;
                    }

                    if (!await HashMatchesAsync(tmp, file.Sha256, token).ConfigureAwait(false))
                    {
                        lastError = "SHA-256 校验不通过";
                        File.Delete(tmp);
                        continue;
                    }

                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                    ok = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                    return (false, "已取消");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 忽略清理失败 */ }
                }
            }

            if (!ok) return (false, $"{file.Name} 下载失败：{lastError}");

            doneBefore += file.Size;
            progress?.Report(new Progress(file.Name, doneBefore, total, (int)(doneBefore * 100 / total)));
        }

        return IsReady(profile)
            ? (true, $"{profile.Title}已就绪（{profile.SizeText}）")
            : (false, "下载完成但文件不完整，请重试");
    }

    private static async Task<bool> HashMatchesAsync(string path, string expected, CancellationToken token)
    {
        await using var fs = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(fs, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant() == expected;
    }

    /// <summary>删除指定模型（下次可重新下载）</summary>
    public static (bool Ok, string Message) Remove(Profile profile)
    {
        try
        {
            var dir = CustomDir ?? profile.Dir;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return (true, $"{profile.Title}已删除");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
