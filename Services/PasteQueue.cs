using System.IO;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Image = System.Windows.Controls.Image;

namespace ChatSnippet.Services;

/// <summary>分段队列中的一段：文本段（RTF/HTML/纯文本）或图片段（PNG 字节）</summary>
public sealed class QueueSegment
{
    public bool IsImage;
    public string Rtf = "", Html = "", Plain = "";
    public byte[]? PngBytes;
}

/// <summary>
/// 分段粘贴队列：飞书/微信等 IM 输入框不支持 HTML/RTF 内嵌图片，
/// 把卡片拆成 文本段→图片段→…，用户连续 Ctrl+V，每粘贴一次自动写入下一段。
/// 图片段用 CF_DIB + PNG（与截图粘贴同格式），文本段保留富文本格式。
/// </summary>
public static class PasteQueue
{
    private static List<QueueSegment> _segs = new();
    private static int _index = -1;
    private static DateTime _lastAdvance = DateTime.MinValue;

    public static bool Active => _index >= 0;
    public static int Total => _segs.Count;
    public static int Position => _index + 1;

    /// <summary>自动粘贴模式：工具模拟 Ctrl+V，键盘钩子不再推进队列</summary>
    public static bool IsAuto { get; private set; }

    /// <summary>队列状态变化（开始/推进/结束），UI 线程触发</summary>
    public static event Action? Changed;

    public static void Start(Card card)
    {
        Cancel();
        List<QueueSegment> segs;
        try { segs = Build(card); }
        catch (Exception ex) { App.Log("分段构建失败: " + ex); return; }
        if (segs.Count == 0) return;
        _segs = segs;
        _index = 0;
        App.Log($"分段粘贴开始：{card.Title} 共 {_segs.Count} 段");
        WriteCurrent();
        Changed?.Invoke();
    }

    public static void Advance()
    {
        if (!Active) return;
        if ((DateTime.Now - _lastAdvance).TotalMilliseconds < 400) return; // 长按防抖
        _lastAdvance = DateTime.Now;
        _index++;
        if (_index >= _segs.Count)
        {
            App.Log("分段粘贴完成");
            Cancel();
            return;
        }
        WriteCurrent();
        Changed?.Invoke();
    }

    public static void Cancel()
    {
        var wasActive = Active;
        _index = -1;
        _segs = new List<QueueSegment>();
        if (wasActive) Changed?.Invoke();
    }

    private static void WriteCurrent()
    {
        _ = WriteCurrentAsync();
    }

    private static Task<bool> WriteCurrentAsync()
    {
        var seg = _segs[_index];
        return ClipboardService.RunAsync(() =>
        {
            if (seg.IsImage)
            {
                using var bmp = new System.Drawing.Bitmap(new MemoryStream(seg.PngBytes!));
                using var bs = new MemoryStream();
                bmp.Save(bs, System.Drawing.Imaging.ImageFormat.Bmp);
                Win32Clipboard.SetItems(new[]
                {
                    (Win32Clipboard.CF_DIB, bs.ToArray()[14..]),
                    (Win32Clipboard.Register("PNG"), seg.PngBytes!),
                });
            }
            else
            {
                Win32Clipboard.SetItems(new[]
                {
                    (Win32Clipboard.CF_UNICODETEXT, Win32Clipboard.Unicode(seg.Plain)),
                    (Win32Clipboard.Register("Rich Text Format"), Win32Clipboard.Utf8(seg.Rtf)),
                    (Win32Clipboard.Register("HTML Format"), Win32Clipboard.Utf8(seg.Html)),
                });
            }
            App.Log($"分段写入 {Position}/{Total} image={seg.IsImage}");
        });
    }

    // ---------- 自动粘贴：切回聊天窗口，逐段写剪贴板并模拟 Ctrl+V ----------

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, bool attach);

    /// <summary>自动粘贴目标窗口标题（提示窗展示，便于用户确认粘贴去向）</summary>
    public static string AutoTargetTitle { get; private set; } = "";

    private static void SendCtrlV()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);       // Ctrl down
        keybd_event(0x56, 0, 0, UIntPtr.Zero);       // V down
        keybd_event(0x56, 0, 2, UIntPtr.Zero);       // V up
        keybd_event(0x11, 0, 2, UIntPtr.Zero);       // Ctrl up
    }

    /// <summary>激活目标窗口：还原最小化 + Alt 解锁前台限制 + AttachThreadInput，校验前台并重试</summary>
    private static async Task<bool> ActivateTargetAsync(IntPtr target)
    {
        if (target == IntPtr.Zero) return false;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            ShowWindowAsync(target, 9); // SW_RESTORE：最小化时先还原
            keybd_event(0x12, 0, 0, UIntPtr.Zero);  // 空按 Alt 解除前台切换限制
            keybd_event(0x12, 0, 2, UIntPtr.Zero);

            var curThread = GetCurrentThreadId();
            var targetThread = GetWindowThreadProcessId(target, out _);
            var fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            var attachFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
            var attachTarget = targetThread != 0 && targetThread != curThread && AttachThreadInput(curThread, targetThread, true);
            try { SetForegroundWindow(target); }
            finally
            {
                if (attachTarget) AttachThreadInput(curThread, targetThread, false);
                if (attachFg) AttachThreadInput(curThread, fgThread, false);
            }
            await Task.Delay(280);
            if (GetForegroundWindow() == target) return true;
            App.Log($"目标窗口激活第 {attempt} 次未确认，重试");
        }
        return false;
    }

    /// <summary>剪切板历史快速粘贴：激活目标窗口后只按一次 Ctrl+V（剪贴板内容由调用方先写好）</summary>
    public static async Task<bool> PasteOnceAsync(IntPtr target)
    {
        var activated = await ActivateTargetAsync(target);
        App.Log($"快捷粘贴目标 hwnd={target} activated={activated}");
        if (!activated) return false;
        await Task.Delay(220); // 等输入框就绪
        SendCtrlV();
        await Task.Delay(120);
        return true;
    }

    /// <summary>一键自动分段粘贴：激活 target 窗口后自动完成全部段，Esc 可中止</summary>
    public static async Task AutoRunAsync(IntPtr target)
    {
        if (!Active) return;
        IsAuto = true;
        AutoTargetTitle = target != IntPtr.Zero ? ForegroundTracker.LastExternalTitle : "";
        try
        {
            var activated = await ActivateTargetAsync(target);
            App.Log($"自动分段目标 hwnd={target} title={AutoTargetTitle} activated={activated}");
            await Task.Delay(300); // 等窗口激活稳定、输入框就绪
            while (Active)
            {
                // 每段粘贴前校验目标仍在前台，被抢焦点时先切回
                if (target != IntPtr.Zero && GetForegroundWindow() != target)
                {
                    App.Log("目标窗口不在前台，重新激活");
                    await ActivateTargetAsync(target);
                }
                var ok = await WriteCurrentAsync();
                Changed?.Invoke();
                if (!ok) { App.Log("自动分段：剪贴板写入失败，中止"); break; }
                SendCtrlV();
                App.Log($"自动粘贴 {Position}/{Total}");
                await Task.Delay(650); // 等目标应用读取剪贴板
                if (!Active) break;    // 用户 Esc 中止
                _index++;
                if (_index >= _segs.Count)
                {
                    App.Log("自动分段粘贴完成");
                    break;
                }
            }
        }
        catch (Exception ex) { App.Log("自动分段异常: " + ex); }
        finally
        {
            IsAuto = false;
            Cancel();
        }
    }

    // ---------- 拆段 ----------

    public static List<QueueSegment> Build(Card card)
    {
        var result = new List<QueueSegment>();
        var doc = RichTextConverter.Deserialize(card.RichXaml);
        if (doc == null) return result;

        FlowDocument? textDoc = null;

        FlowDocument TextDoc() => textDoc ??= new FlowDocument
        {
            FontFamily = doc.FontFamily,
            FontSize = doc.FontSize
        };

        void Flush()
        {
            if (textDoc == null) return;
            var plain = RichTextConverter.ToPlainText(textDoc).Trim();
            if (plain.Length > 0)
                result.Add(new QueueSegment
                {
                    Rtf = RichTextConverter.ToRtf(textDoc),
                    Html = HtmlConverter.ToCfHtml(textDoc),
                    Plain = plain
                });
            textDoc = null;
        }

        void AddImage(Image img)
        {
            var png = ImageToPng(img);
            if (png == null) return;
            Flush();
            result.Add(new QueueSegment { IsImage = true, PngBytes = png });
        }

        // 先取出全部 block 并清空原文档，使 block 可直接挂到新文档
        var blocks = doc.Blocks.ToList();
        doc.Blocks.Clear();

        foreach (var block in blocks)
        {
            switch (block)
            {
                case BlockUIContainer buc when buc.Child is Image bi:
                    AddImage(bi);
                    break;
                case Paragraph p when HasImage(p):
                    SplitParagraph(p, TextDoc, AddImage);
                    break;
                default:
                    TextDoc().Blocks.Add(block);
                    break;
            }
        }
        Flush();
        return result;
    }

    private static bool HasImage(Paragraph p) => p.Inlines.Any(ContainsImage);

    private static bool ContainsImage(Inline inl) => inl switch
    {
        InlineUIContainer { Child: Image } => true,
        Span s => s.Inlines.Any(ContainsImage),
        _ => false
    };

    /// <summary>段落内图片把段落拆成 图前文本/图/图后文本</summary>
    private static void SplitParagraph(Paragraph p, Func<FlowDocument> getDoc, Action<Image> addImage)
    {
        Paragraph? cur = null;
        foreach (var inl in p.Inlines.ToList())
        {
            if (inl is InlineUIContainer { Child: Image img })
            {
                cur = null;
                addImage(img);
                continue;
            }
            if (cur == null)
            {
                cur = new Paragraph
                {
                    FontFamily = p.FontFamily,
                    FontSize = p.FontSize,
                    FontWeight = p.FontWeight,
                    Foreground = p.Foreground,
                    Background = p.Background
                };
                getDoc().Blocks.Add(cur);
            }
            p.Inlines.Remove(inl);
            cur.Inlines.Add(inl);
        }
    }

    private static byte[]? ImageToPng(Image img)
    {
        if (img.Source is not BitmapSource bmp) return null;
        try
        {
            var scale = bmp.PixelWidth > 800 ? 800.0 / bmp.PixelWidth : 1.0;
            BitmapSource outBmp = scale < 1
                ? new TransformedBitmap(bmp, new ScaleTransform(scale, scale))
                : bmp;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(outBmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}
