using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ChatSnippet.Services;

/// <summary>剪贴板写入：文本、图片、链接，带重试</summary>
public static class ClipboardService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>整卡复制：富文本卡走 RTF 图文混排；单图卡复制图片；其余按文本形态</summary>
    public static void CopyCard(Card card)
    {
        if (!string.IsNullOrWhiteSpace(card.RichXaml))
        {
            CopyRich(card);
            return;
        }
        if (card.Blocks.Count == 1 && card.Blocks[0].Type == "img")
        {
            CopyImage(card.Blocks[0].Src);
            return;
        }
        SetTextWithRetry(CardAsText(card));
    }

    /// <summary>
    /// 复制操作放到独立 STA 后台线程执行：系统剪贴板被占用/锁死时，
    /// 阻塞只发生在后台，界面线程永不冻结。
    /// </summary>
    public static Task<bool> RunAsync(Action action)
    {
        var tcs = new TaskCompletionSource<bool>();
        var t = new Thread(() =>
        {
            try { action(); tcs.SetResult(true); }
            catch (Exception ex) { App.Log("后台复制失败: " + ex); tcs.SetResult(false); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return tcs.Task;
    }

    /// <summary>把 OLE 剪贴板的延迟渲染格式强制落盘，避免控件释放后读不到内容</summary>
    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int OleFlushClipboard();

    /// <summary>
    /// 富文本卡复制：一次写入 CF_RTF（Word 系）+ CF_HTML 内嵌 base64 图（QQ/微信/飞书系）+ 纯文本兜底。
    /// WPF DataObject copy=true 立即物化，不依赖任何控件存活。
    /// </summary>
    public static void CopyRich(Card card)
    {
        var doc = RichTextConverter.Deserialize(card.RichXaml);
        if (doc == null)
        {
            SetTextWithRetry(card.PlainText ?? CardAsText(card));
            return;
        }

        var rtf = RichTextConverter.ToRtf(doc);
        var html = HtmlConverter.ToCfHtml(doc);
        var plain = RichTextConverter.ToPlainText(doc);

        // Win32 API 直写剪贴板：数据立即归系统持有，不经过 OLE，避免 OLE 数据源异常导致卡死/失败
        Win32Clipboard.SetItems(new[]
        {
            (Win32Clipboard.CF_UNICODETEXT, Win32Clipboard.Unicode(plain)),
            (Win32Clipboard.Register("Rich Text Format"), Win32Clipboard.Utf8(rtf)),
            (Win32Clipboard.Register("HTML Format"), Win32Clipboard.Utf8(html)),
        });
        App.Log($"富文本复制成功 rtfLen={rtf.Length} htmlLen={html.Length} picts={rtf.Split(@"\pict").Length - 1}");
    }

    /// <summary>整卡的纯文本形态</summary>
    public static string CardAsText(Card card)
    {
        var sb = new StringBuilder();
        foreach (var b in card.Blocks)
        {
            switch (b.Type)
            {
                case "text":
                    if (!string.IsNullOrWhiteSpace(b.Content)) sb.AppendLine(b.Content.Trim());
                    break;
                case "hyperlink":
                    var line = string.IsNullOrWhiteSpace(b.Text) ? b.Url : $"{b.Text} {b.Url}";
                    if (!string.IsNullOrWhiteSpace(line)) sb.AppendLine(line);
                    break;
                case "img":
                    if (!string.IsNullOrWhiteSpace(b.Src)) sb.AppendLine(b.Src);
                    break;
            }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>单块复制</summary>
    public static void CopyBlock(ContentBlock b)
    {
        switch (b.Type)
        {
            case "text":
                SetTextWithRetry(b.Content ?? "");
                break;
            case "img":
                CopyImage(b.Src);
                break;
            case "hyperlink":
                var line = string.IsNullOrWhiteSpace(b.Text) ? b.Url : $"{b.Text} {b.Url}";
                SetTextWithRetry(line ?? "");
                break;
        }
    }

    /// <summary>图片复制：本地路径直接读，远程 URL 下载后以 CF_DIB + PNG 双格式写入，失败降级为复制路径文本</summary>
    public static void CopyImage(string? src)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(src)) throw new InvalidOperationException("图片路径为空");
            byte[] fileBytes;
            if (File.Exists(src))
            {
                fileBytes = File.ReadAllBytes(src);
            }
            else if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                fileBytes = Http.GetByteArrayAsync(src).GetAwaiter().GetResult();
            }
            else
            {
                throw new FileNotFoundException("图片文件不存在", src);
            }

            using var bmp = new System.Drawing.Bitmap(new MemoryStream(fileBytes));
            // CF_DIB：BMP 字节去掉 14 字节文件头
            using var bmpStream = new MemoryStream();
            bmp.Save(bmpStream, System.Drawing.Imaging.ImageFormat.Bmp);
            var dib = bmpStream.ToArray()[14..];
            // PNG 格式（QQ/微信等新客户端支持）
            using var pngStream = new MemoryStream();
            bmp.Save(pngStream, System.Drawing.Imaging.ImageFormat.Png);

            Win32Clipboard.SetItems(new[]
            {
                (Win32Clipboard.CF_DIB, dib),
                (Win32Clipboard.Register("PNG"), pngStream.ToArray()),
            });
        }
        catch (Exception ex)
        {
            App.Log("图片复制失败，降级为路径文本: " + ex.Message);
            SetTextWithRetry(src ?? "");
        }
    }

    private static BitmapImage LoadFromUri(Uri uri)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.UriSource = uri;
        b.EndInit();
        b.Freeze();
        return b;
    }

    /// <summary>文本写入剪贴板，剪贴板被占用时重试</summary>
    public static void SetTextWithRetry(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Win32Clipboard.SetItems(new[] { (Win32Clipboard.CF_UNICODETEXT, Win32Clipboard.Unicode(text)) });
    }

    /// <summary>
    /// 把剪切板历史一条记录写回剪贴板：图片写 DIB+PNG，富文本写 HTML+RTF+纯文本，纯文本只写文本。
    /// <paramref name="asPlainText"/> 为真时一律只写纯文本（Shift+Enter 用）。
    /// </summary>
    public static void CopyClip(ClipItem item, bool asPlainText = false)
    {
        if (asPlainText || item.Kind == "text")
        {
            SetTextWithRetry(item.Text);
            return;
        }
        if (item.Kind == "image")
        {
            CopyImage(item.AssetPath);
            return;
        }
        var payload = ClipStore.ReadRich(item);
        if (payload == null)
        {
            SetTextWithRetry(item.Text);
            return;
        }
        var items = new List<(uint format, byte[] data)>();
        if (!string.IsNullOrEmpty(payload.Html))
            items.Add((Win32Clipboard.Register("HTML Format"), Win32Clipboard.Utf8(payload.Html)));
        if (!string.IsNullOrEmpty(payload.Rtf))
            items.Add((Win32Clipboard.Register("Rich Text Format"),
                Encoding.Latin1.GetBytes(payload.Rtf.TrimEnd('\0') + "\0")));
        items.Add((Win32Clipboard.CF_UNICODETEXT, Win32Clipboard.Unicode(payload.Plain)));
        Win32Clipboard.SetItems(items);
    }
}

/// <summary>
/// Win32 剪贴板直写：OpenClipboard → EmptyClipboard → SetClipboardData。
/// 数据写入后立即归系统持有（无延迟渲染、无 OLE 数据源），进程退出不影响粘贴。
/// </summary>
public static class Win32Clipboard
{
    public const uint CF_UNICODETEXT = 13;
    public const uint CF_DIB = 8;
    private const uint GMEM_MOVEABLE = 0x0002;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EmptyClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
    public static extern uint RegisterClipboardFormat(string lpszFormat);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    public static uint Register(string format) => RegisterClipboardFormat(format);

    /// <summary>文本编码为带结尾 \0 的字节</summary>
    public static byte[] Unicode(string s) => Encoding.Unicode.GetBytes(s + "\0");
    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    /// <summary>原子写入一组剪贴板格式，被占用时重试 5 次</summary>
    public static void SetItems(IEnumerable<(uint format, byte[] data)> items)
    {
        for (var i = 0; i < 5; i++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                if (i == 4) throw new InvalidOperationException("OpenClipboard 持续失败：剪贴板被其他程序占用");
                Thread.Sleep(100);
                continue;
            }
            try
            {
                EmptyClipboard();
                foreach (var (format, data) in items)
                {
                    var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
                    if (h == IntPtr.Zero) throw new OutOfMemoryException("GlobalAlloc 失败");
                    var p = GlobalLock(h);
                    System.Runtime.InteropServices.Marshal.Copy(data, 0, p, data.Length);
                    GlobalUnlock(h);
                    if (SetClipboardData(format, h) == IntPtr.Zero)
                        throw new InvalidOperationException($"SetClipboardData 失败 format={format}");
                    // 成功后内存所有权归系统，不能释放
                }
                return;
            }
            finally { CloseClipboard(); }
        }
    }
}
