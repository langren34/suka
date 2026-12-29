using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ChatSnippet.Services;

/// <summary>
/// PP-OCRv5（mobile det + rec）本地推理：检测文本行 → 逐行识别 → 按位置拼回文本。
/// 完全在本机 CPU 上跑，模型外置（见 <see cref="OcrModels"/>），图片不出本机。
/// </summary>
public static class PpOcrEngine
{
    private const int DetLimit = 1600;      // 检测输入长边上限
    private const int SliceMax = 1600;      // 长截图切片高度（超过则分片识别）
    private const int SliceOverlap = 48;    // 切片重叠，避免文字行被切断
    private const int RecHeight = 48;       // 识别输入固定高度
    private const int RecMaxWidth = 1440;   // 单次识别宽度上限（48 高换算后），更宽的行拆开识别
    private const float DetThresh = 0.3f;   // 概率图二值化阈值
    private const float BoxThresh = 0.5f;   // 文本框平均置信度下限
    private const float UnclipRatio = 1.6f; // 文本框外扩比例（DB 训练时文字区域被收缩过）

    private static readonly object Gate = new();
    private static InferenceSession? _det;
    private static InferenceSession? _rec;
    private static string[]? _charset;
    private static string[]? _dict;
    private static bool _initFailed;

    public static string LastError { get; private set; } = "";

    public static string EngineLabel =>
        _det != null && _rec != null
            ? $"{OcrModels.Active.Title} · {OcrModels.Active.Engine}（本机 CPU）"
            : OcrModels.ActiveReady ? "模型未加载" : $"{OcrModels.Active.Title}未下载";

    public static bool Ready
    {
        get
        {
            Init();
            return _det != null && _rec != null;
        }
    }

    /// <summary>模型文件被删除或重新下载后调用，下次识别重建会话</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _det?.Dispose();
            _rec?.Dispose();
            _det = null;
            _rec = null;
            _charset = null;
            _initFailed = false;
            LastError = "";
        }
    }

    private static bool Init()
    {
        lock (Gate)
        {
            if (_det != null && _rec != null) return true;
            if (_initFailed) return false;
            if (!OcrModels.ActiveReady)
            {
                LastError = "模型未下载";
                return false;
            }

            try
            {
                var options = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    IntraOpNumThreads = Math.Min(4, Math.Max(1, Environment.ProcessorCount)),
                    // 不用 CPU 内存池：识别是偶尔跑的批处理，缓存下来的大块内存会把常驻内存顶高
                    EnableCpuMemArena = false
                };
                _det = new InferenceSession(OcrModels.DetPath, options);
                _rec = new InferenceSession(OcrModels.RecPath, options);
                _dict = LoadDict();
                LastError = "";
                App.Log($"OCR 模型已加载：{OcrModels.Active.Title}（{OcrModels.Active.Engine}），字典 {_dict.Length} 条");
                return true;
            }
            catch (Exception ex)
            {
                _initFailed = true;
                LastError = ex.Message;
                _det?.Dispose();
                _rec?.Dispose();
                _det = null;
                _rec = null;
                App.Log("OCR 模型加载失败: " + ex);
                return false;
            }
        }
    }

    private static string[] LoadDict()
    {
        var lines = File.ReadAllLines(OcrModels.DictPath, Encoding.UTF8).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count > 0) lines[0] = lines[0].TrimStart('\uFEFF');
        return lines.Where(l => l.Length > 0).ToArray();
    }

    /// <summary>按模型的类别数确定字符表：0 = blank，末尾可能还有一个空格字符</summary>
    private static string[] Charset(int classes)
    {
        if (_charset != null) return _charset;
        var dict = _dict ?? Array.Empty<string>();
        // 字典里若已含单个空格，模型不会再额外输出空格类
        var hasSpace = dict.Any(d => d == " ");
        if (classes == dict.Length + 2 || (classes == dict.Length + 1 && !hasSpace))
        {
            var withSpace = hasSpace ? dict : dict.Append(" ").ToArray();
            if (classes == withSpace.Length + 1)
                return _charset = new[] { "" }.Concat(withSpace).ToArray();
        }
        if (classes == dict.Length + 1)
            return _charset = new[] { "" }.Concat(dict).ToArray();
        if (classes == dict.Length + 2)
            return _charset = new[] { "" }.Concat(dict).Append(" ").ToArray();

        // 兜底：类别数和字典对不上时按可容纳长度截断，避免越界
        App.Log($"OCR 字符表与模型不匹配：类别 {classes}，字典 {dict.Length}");
        var padded = dict.Take(Math.Max(1, classes - 1)).ToList();
        while (padded.Count < classes - 1) padded.Add("");
        return _charset = new[] { "" }.Concat(padded).ToArray();
    }

    // ---------------- 对外入口 ----------------

    public static Task<string> RecognizeAsync(byte[] image) => Task.Run(() => Recognize(image));

    /// <summary>识别图片文字，按行返回；不可用或无文字时返回空串</summary>
    public static string Recognize(byte[] imageBytes)
    {
        if (imageBytes == null || imageBytes.Length == 0) return "";
        if (!Init()) return "";

        var sw = Stopwatch.StartNew();
        try
        {
            using var bmp = Decode(imageBytes);
            if (bmp == null) return "";

            var results = new List<(double Y, double X, string Text)>();
            foreach (var slice in Slices(bmp))
            {
                try
                {
                    var boxes = DetectBoxes(slice.Bitmap);
                    foreach (var box in SortBoxes(boxes))
                    {
                        var rect = Rectangle.Intersect(
                            new Rectangle(box.X, box.Y, box.W, box.H),
                            new Rectangle(0, 0, slice.Bitmap.Width, slice.Bitmap.Height));
                        if (rect.Width < 4 || rect.Height < 4) continue;

                        var text = RecognizeLine(slice.Bitmap, rect);
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        results.Add((slice.OffsetY + box.Y, slice.OffsetX + box.X, text.Trim()));
                    }
                }
                finally
                {
                    if (slice.Owner) slice.Bitmap.Dispose();
                }
            }

            // 切片重叠区会把同一行识别两次，去掉相邻重复
            var lines = new List<(double Y, string Text)>();
            foreach (var item in results.OrderBy(r => r.Y).ThenBy(r => r.X))
            {
                if (lines.Count > 0)
                {
                    var prev = lines[^1];
                    if (prev.Text == item.Text && Math.Abs(prev.Y - item.Y) < SliceOverlap) continue;
                }
                lines.Add((item.Y, item.Text));
            }

            var text2 = string.Join("\n", lines.Select(l => l.Text)).Trim();
            if (sw.ElapsedMilliseconds > 1500)
                App.Log($"OCR 耗时 {sw.ElapsedMilliseconds} ms，{bmp.Width}×{bmp.Height}，{lines.Count} 行");
            return text2;
        }
        catch (Exception ex)
        {
            App.Log("OCR 识别失败: " + ex.Message);
            return "";
        }
    }

    private readonly record struct SliceInfo(Bitmap Bitmap, int OffsetX, int OffsetY, bool Owner);

    private static List<SliceInfo> Slices(Bitmap bmp)
    {
        var list = new List<SliceInfo>();
        if (bmp.Height <= SliceMax)
        {
            list.Add(new SliceInfo(bmp, 0, 0, false));
            return list;
        }

        var y = 0;
        while (y < bmp.Height)
        {
            var h = Math.Min(SliceMax, bmp.Height - y);
            var rect = new Rectangle(0, y, bmp.Width, h);
            var slice = bmp.Clone(rect, PixelFormat.Format32bppArgb);
            list.Add(new SliceInfo(slice, 0, y, true));
            if (y + h >= bmp.Height) break;
            y += h - SliceOverlap;
        }
        return list;
    }

    // ---------------- 检测 ----------------

    private readonly record struct Box(int X, int Y, int W, int H);

    private static List<Box> DetectBoxes(Bitmap slice)
    {
        var w = slice.Width;
        var h = slice.Height;

        // 长边压到 DetLimit 内；小图放大，提升小字识别率
        double scale = 1;
        var maxSide = Math.Max(w, h);
        if (maxSide > DetLimit) scale = DetLimit / (double)maxSide;
        else if (maxSide < 800) scale = Math.Min(2.5, 800.0 / maxSide);

        var dstW = Math.Max(32, (int)(Math.Round(w * scale / 32.0) * 32));
        var dstH = Math.Max(32, (int)(Math.Round(h * scale / 32.0) * 32));
        var sx = dstW / (double)w;
        var sy = dstH / (double)h;

        using var resized = Resize(slice, dstW, dstH);
        var pixels = ReadBgra(resized);
        var plane = dstW * dstH;
        var tensor = new DenseTensor<float>(new[] { 1, 3, dstH, dstW });
        var span = tensor.Buffer.Span;
        for (var i = 0; i < plane; i++)
        {
            var b = pixels[i * 4] / 255f;
            var g = pixels[i * 4 + 1] / 255f;
            var r = pixels[i * 4 + 2] / 255f;
            span[i] = (r - 0.485f) / 0.229f;
            span[plane + i] = (g - 0.456f) / 0.224f;
            span[2 * plane + i] = (b - 0.406f) / 0.225f;
        }

        float[] map;
        int mapW, mapH;
        using (var results = _det!.Run(new[] { NamedOnnxValue.CreateFromTensor(InputName(_det), tensor) }))
        {
            var dense = (DenseTensor<float>)results[0].AsTensor<float>();
            var dims = dense.Dimensions;
            mapH = dims[^2];
            mapW = dims[^1];
            map = dense.Buffer.Span[..(mapW * mapH)].ToArray();
        }

        var boxes = new List<Box>();
        var visited = new bool[mapW * mapH];
        var stack = new Stack<int>();
        for (var idx = 0; idx < map.Length; idx++)
        {
            if (visited[idx] || map[idx] < DetThresh) continue;

            visited[idx] = true;
            stack.Push(idx);
            int minX = mapW, maxX = -1, minY = mapH, maxY = -1, count = 0;
            double probSum = 0;

            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                var cy = cur / mapW;
                var cx = cur - cy * mapW;
                count++;
                probSum += map[cur];
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;

                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= mapH) continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = cx + dx;
                        if (nx < 0 || nx >= mapW) continue;
                        var nIdx = ny * mapW + nx;
                        if (visited[nIdx] || map[nIdx] < DetThresh) continue;
                        visited[nIdx] = true;
                        stack.Push(nIdx);
                    }
                }
            }

            if (count < 12) continue;
            if (probSum / count < BoxThresh) continue;

            // 映射回切片坐标
            var x0 = (int)Math.Floor(minX / sx);
            var y0 = (int)Math.Floor(minY / sy);
            var x1 = (int)Math.Ceiling((maxX + 1) / sx);
            var y1 = (int)Math.Ceiling((maxY + 1) / sy);
            var bw = x1 - x0;
            var bh = y1 - y0;
            if (bw < 3 || bh < 3) continue;

            // DB 输出的是收缩后的区域，按面积/周长估外扩量，再补一圈像素
            var area = (double)bw * bh;
            var perimeter = 2.0 * (bw + bh);
            var pad = Math.Min(area * UnclipRatio / perimeter, bh * 0.6) + 1;
            x0 = (int)Math.Floor(x0 - pad);
            y0 = (int)Math.Floor(y0 - pad * 0.5);
            x1 = (int)Math.Ceiling(x1 + pad);
            y1 = (int)Math.Ceiling(y1 + pad * 0.5);

            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(w, x1);
            y1 = Math.Min(h, y1);
            if (x1 - x0 < 4 || y1 - y0 < 4) continue;

            boxes.Add(new Box(x0, y0, x1 - x0, y1 - y0));
        }

        return MergeSameLine(boxes);
    }

    /// <summary>同一行被切成几段时合并成一段；不同行的竖直重叠不足则不合并</summary>
    private static List<Box> MergeSameLine(List<Box> boxes)
    {
        var merged = true;
        while (merged && boxes.Count > 1)
        {
            merged = false;
            for (var i = 0; i < boxes.Count && !merged; i++)
            {
                for (var j = i + 1; j < boxes.Count; j++)
                {
                    var a = boxes[i];
                    var b = boxes[j];
                    var overlapY = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
                    var minH = Math.Min(a.H, b.H);
                    if (overlapY < minH * 0.6) continue;

                    var gap = b.X > a.X + a.W ? b.X - (a.X + a.W) : a.X - (b.X + b.W);
                    if (gap > minH * 0.6) continue;

                    var x0 = Math.Min(a.X, b.X);
                    var y0 = Math.Min(a.Y, b.Y);
                    var x1 = Math.Max(a.X + a.W, b.X + b.W);
                    var y1 = Math.Max(a.Y + a.H, b.Y + b.H);
                    boxes[i] = new Box(x0, y0, x1 - x0, y1 - y0);
                    boxes.RemoveAt(j);
                    merged = true;
                    break;
                }
            }
        }
        return boxes;
    }

    private static IEnumerable<Box> SortBoxes(List<Box> boxes)
    {
        // 行优先：先按上下分带（半个行高为容差），再从左到右
        var ordered = new List<Box>();
        foreach (var box in boxes.OrderBy(b => b.Y + b.H / 2.0).ThenBy(b => b.X))
        {
            var centerY = box.Y + box.H / 2.0;
            var insert = ordered.Count;
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                var c = ordered[i];
                var cy = c.Y + c.H / 2.0;
                if (Math.Abs(cy - centerY) <= Math.Min(c.H, box.H) * 0.5)
                {
                    if (c.X > box.X) insert = i;
                    else break;
                }
            }
            ordered.Insert(insert, box);
        }
        return ordered;
    }

    // ---------------- 识别 ----------------

    private static string RecognizeLine(Bitmap slice, Rectangle rect)
    {
        var ratio = RecHeight / (double)rect.Height;
        var width = Math.Max(8, (int)Math.Round(rect.Width * ratio));
        using var cropped = slice.Clone(rect, PixelFormat.Format32bppArgb);
        using var line = Resize(cropped, width, RecHeight);
        if (width <= RecMaxWidth) return RunRec(line);

        var sb = new StringBuilder();
        for (var x = 0; x < width; x += RecMaxWidth)
        {
            var cw = Math.Min(RecMaxWidth, width - x);
            if (cw < 8) break;
            using var chunk = line.Clone(new Rectangle(x, 0, cw, RecHeight), PixelFormat.Format32bppArgb);
            sb.Append(RunRec(chunk));
        }
        return sb.ToString();
    }

    private static string RunRec(Bitmap line)
    {
        var w = line.Width;
        var h = line.Height;
        var pixels = ReadBgra(line);
        var plane = w * h;
        var tensor = new DenseTensor<float>(new[] { 1, 3, h, w });
        var span = tensor.Buffer.Span;
        for (var i = 0; i < plane; i++)
        {
            span[i] = pixels[i * 4 + 2] / 127.5f - 1f;         // R
            span[plane + i] = pixels[i * 4 + 1] / 127.5f - 1f; // G
            span[2 * plane + i] = pixels[i * 4] / 127.5f - 1f; // B
        }

        using var results = _rec!.Run(new[] { NamedOnnxValue.CreateFromTensor(InputName(_rec), tensor) });
        var dense = (DenseTensor<float>)results[0].AsTensor<float>();
        var dims = dense.Dimensions;
        var steps = dims[^2];
        var classes = dims[^1];
        var data = dense.Buffer.Span;
        var charset = Charset(classes);

        var sb = new StringBuilder();
        var last = -1;
        double probSum = 0;
        var chars = 0;
        for (var t = 0; t < steps; t++)
        {
            var offset = t * classes;
            var best = 0;
            var bestVal = data[offset];
            for (var c = 1; c < classes; c++)
            {
                var v = data[offset + c];
                if (v > bestVal) { bestVal = v; best = c; }
            }
            if (best == 0 || best == last) { last = best; continue; }
            last = best;
            if (best < charset.Length && charset[best].Length > 0)
            {
                sb.Append(charset[best]);
                probSum += bestVal;
                chars++;
            }
        }

        var text = sb.ToString().Trim();
        if (chars > 0 && probSum / chars < 0.3) return ""; // 低置信度噪声
        return text;
    }

    // ---------------- 图像工具 ----------------

    private static string InputName(InferenceSession session) => session.InputMetadata.Keys.First();

    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            using var src = new Bitmap(ms);
            var copy = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(copy);
            g.Clear(Color.White);
            g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
            return copy;
        }
        catch (Exception ex)
        {
            App.Log("OCR 图片解码失败: " + ex.Message);
            return null;
        }
    }

    private static Bitmap Resize(Bitmap src, int width, int height)
    {
        var dst = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.White);
        g.DrawImage(src, new Rectangle(0, 0, width, height));
        return dst;
    }

    private static byte[] ReadBgra(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * bmp.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
