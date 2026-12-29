using System.IO;

namespace ChatSnippet.Services;

/// <summary>
/// 图片文字识别的对外入口：引擎是外置的 PP-OCRv5 模型（<see cref="PpOcrEngine"/>），
/// 模型按需下载到 %APPDATA%\ChatSnippet\models\ppocrv5，图片只在本机识别、不外传。
/// </summary>
public static class OcrService
{
    /// <summary>当前模型的三个文件已下载（不代表会话已建好），队列据此决定要不要排队</summary>
    public static bool Available => OcrModels.ActiveReady;

    /// <summary>模型可用且推理会话已就绪</summary>
    public static bool Ready => PpOcrEngine.Ready;

    public static string EngineLabel => PpOcrEngine.EngineLabel;

    public static string LastError => PpOcrEngine.LastError;

    /// <summary>模型重新下载或删除后调用，重置推理会话</summary>
    public static void ResetEngine()
    {
        PpOcrEngine.Reset();
        // 换模型后同一张卡要能再次入队（队列内按「卡片 + 指纹」去重，切回旧模型时也要重新识别）
        OcrQueue.ResetKnown();
    }

    /// <summary>识别图片文字，返回按行拼接的文本；无法识别时返回空串</summary>
    public static Task<string> RecognizeAsync(byte[] image) => PpOcrEngine.RecognizeAsync(image);

    /// <summary>同步识别（诊断与基准测试用）</summary>
    public static string Recognize(byte[] image) => PpOcrEngine.Recognize(image);

    /// <summary>兼容旧调用：PP-OCRv5 不存在「每字一行」退化问题，直接识别</summary>
    public static Task<string> RecognizeStableAsync(byte[] image) => PpOcrEngine.RecognizeAsync(image);

    /// <summary>从富文本卡（XamlPackage 的 base64）里取出内嵌图片；没有图片返回空列表</summary>
    public static List<byte[]> TryReadRichImages(string? richXamlBase64)
    {
        var images = new List<byte[]>();
        if (string.IsNullOrWhiteSpace(richXamlBase64)) return images;
        try
        {
            var packageBytes = Convert.FromBase64String(richXamlBase64);
            using var ms = new MemoryStream(packageBytes);
            using var package = System.IO.Packaging.Package.Open(ms, FileMode.Open, FileAccess.Read);
            foreach (var part in package.GetParts())
            {
                var type = part.ContentType ?? "";
                if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = part.GetStream();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                if (buffer.Length > 0) images.Add(buffer.ToArray());
            }
        }
        catch (Exception ex)
        {
            App.Log("读取富文本内嵌图片失败: " + ex.Message);
        }
        return images;
    }

    /// <summary>把卡片里图片块的路径 / data URI 读成字节；网络地址不处理</summary>
    public static byte[]? TryReadImageBytes(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var idx = src.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return null;
                return Convert.FromBase64String(src[(idx + 7)..]);
            }
            if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return null;
            return File.Exists(src) ? File.ReadAllBytes(src) : null;
        }
        catch
        {
            return null;
        }
    }
}
