using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ChatSnippet.Services;

/// <summary>
/// 剪切板监听：消息专用窗口收 <c>WM_CLIPBOARDUPDATE</c>，单线程 STA 读取 → ClipStore 入库。
/// 只监听、不拦截；读失败不重试到卡死，读写都带退避。
///
/// 三个关键坑（参考 vPaste 的实测记录）：
/// 1. QQ/飞书一次复制会先发纯文本、10–22ms 后再补 HTML，必须按“格式补齐窗口”合并，否则一条变两条；
/// 2. 剪贴板被别的进程锁住是常态，读要重试（10 次，8ms→40ms 退避）；
/// 3. 自己写剪贴板（复制卡片、从历史粘贴）必须打标记跳过，否则会自我回环。
/// </summary>
public static class ClipWatcher
{
    // ---------- 对外状态 ----------

    /// <summary>记录开关（设置里的「记录剪贴板历史」）</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>暂停到什么时候（UTC）；暂停期间不记录</summary>
    private static DateTime _pausedUntil = DateTime.MinValue;

    public static bool Paused => DateTime.UtcNow < _pausedUntil;

    public static TimeSpan PauseRemaining =>
        Paused ? _pausedUntil - DateTime.UtcNow : TimeSpan.Zero;

    public static void Pause(TimeSpan span)
    {
        _pausedUntil = DateTime.UtcNow + span;
        App.Log($"剪切板记录暂停 {span.TotalMinutes:F0} 分钟");
    }

    public static void Resume()
    {
        _pausedUntil = DateTime.MinValue;
        App.Log("剪切板记录已恢复");
    }

    /// <summary>按进程名忽略（小写，如 keepass.exe）</summary>
    public static HashSet<string> IgnoredApps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static ClipStore? Store { get; private set; }

    /// <summary>历史有变化（新增 / 去重上移 / 删除），可能在后台线程触发</summary>
    public static event Action? ItemsChanged;

    public static int MaxItems { get; set; } = 300;
    public static int MaxImages { get; set; } = 50;
    public static long MaxBytes { get; set; } = 50L * 1024 * 1024;

    private const int TextLimit = 500_000;          // 纯文本字符上限
    private const long RichLimit = 4L * 1024 * 1024; // HTML+RTF 总字节上限
    private const long ImageLimit = 5L * 1024 * 1024; // 图片 PNG 字节上限（超过先缩放再试）

    // ---------- 启动 / 停止 ----------

    private static HwndSource? _source;
    private static BlockingCollection<uint>? _queue;
    private static Thread? _worker;
    private static uint _lastSequence;
    private static long _lastSavedId;
    private static string _lastSavedText = "";
    private static string _lastSavedKind = "";
    private static DateTime _lastSavedAt = DateTime.MinValue;
    private static DateTime _suppressUntil = DateTime.MinValue;

    public static bool Running => _source != null;

    /// <summary>必须在 UI 线程调用（创建消息专用窗口）</summary>
    public static void Start(ClipStore store)
    {
        Store = store;
        if (_source != null) return;

        _queue = new BlockingCollection<uint>();
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "ClipCapture" };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();

        var parameters = new HwndSourceParameters("ChatSnippetClipListener")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE：消息专用窗口，不占桌面、不进 Alt+Tab
        };
        _source = new HwndSource(parameters) { RootVisual = null };
        _source.AddHook(Hook);
        AddClipboardFormatListener(_source.Handle);
        App.Log("剪切板监听已启动");
    }

    public static void Stop()
    {
        if (_source != null)
        {
            RemoveClipboardFormatListener(_source.Handle);
            _source.RemoveHook(Hook);
            _source.Dispose();
            _source = null;
        }
        _queue?.CompleteAdding();
        _queue = null;
        _worker = null;
        App.Log("剪切板监听已停止");
    }

    /// <summary>本程序自己写剪贴板前调用：接下来的 1.2 秒内的变化不记录</summary>
    public static void NoteInternalWrite()
    {
        _suppressUntil = DateTime.UtcNow.AddMilliseconds(1200);
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_CLIPBOARDUPDATE = 0x031D;
        if (msg == WM_CLIPBOARDUPDATE)
        {
            var seq = GetClipboardSequenceNumber();
            try { _queue?.Add(seq); } catch (InvalidOperationException) { /* 已停止 */ }
        }
        return IntPtr.Zero;
    }

    private static void WorkerLoop()
    {
        foreach (var seq in _queue!.GetConsumingEnumerable())
        {
            try { Process(seq); }
            catch (Exception ex) { App.Log("剪切板采集异常: " + ex.Message); }
        }
    }

    private static void Process(uint sequence)
    {
        if (sequence != 0 && sequence == _lastSequence) return;
        _lastSequence = sequence;

        if (!Enabled) return;
        if (Paused) return;
        if (DateTime.UtcNow < _suppressUntil)
        {
            App.Log("剪切板变化来自本程序写入，跳过");
            return;
        }
        if (Store == null) return;

        var snap = ReadWithRetry();
        if (snap == null) return;
        if (snap.Internal)
        {
            App.Log("剪切板带内部标记，跳过");
            return;
        }

        // 格式补齐：只拿到纯文本时等一小会儿，看同一次复制的富文本是否补上
        // QQ/飞书约 10–22ms 补 HTML，浏览器可达 86–100ms；慢机/剪贴板被占用时会拖到 200ms 以上，
        // 所以最多等 5 轮（约 0.3 秒），一旦补上就合并，避免同一次复制被记成「文本 + 富文本」两条
        if (IsTextOnly(snap))
        {
            var grace = GraceMs(snap.Source);
            for (var round = 0; round < 5; round++)
            {
                Thread.Sleep(round == 0 ? grace : 55);
                var second = ReadWithRetry();
                if (second == null) continue;
                if (second.Internal) return;
                if (!IsTextOnly(second) && second.Text == snap.Text)
                {
                    App.Log("剪切板格式补齐：纯文本 + 富文本合并为一条");
                    snap = second;
                    break;
                }
                if (second.Text != snap.Text)
                {
                    // 第二次读到的是另一次复制：先存当前，另一条由它的消息自行处理
                    App.Log("补齐窗口内出现不同内容，按两条分别记录");
                    break;
                }
            }
        }

        Save(Store, snap);
    }

    private static int GraceMs(string source) =>
        source.Contains("chrome", StringComparison.OrdinalIgnoreCase) ? 100 : 50;

    private static bool IsTextOnly(Snapshot s) =>
        s.Text.Length > 0 && s.Html.Length == 0 && s.Rtf.Length == 0 && s.Png == null && s.Dib == null;

    /// <summary>读一次剪贴板（失败重试 10 次，8ms 起、40ms 封顶）</summary>
    private static Snapshot? ReadWithRetry()
    {
        var delay = 8;
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var snap = TryReadSnapshot();
            if (snap != null) return snap;
            Thread.Sleep(delay);
            delay = Math.Min(40, delay + 6);
        }
        App.Log("剪切板读取失败：重试 10 次仍被占用");
        return null;
    }

    /// <summary>供测试与「立即记录」用：直接抓当前剪贴板并入库</summary>
    public static bool CaptureCurrent(ClipStore store)
    {
        var snap = ReadWithRetry();
        if (snap == null || snap.Internal) return false;
        if (IsTextOnly(snap))
        {
            Thread.Sleep(GraceMs(snap.Source));
            var second = ReadWithRetry();
            if (second != null && !second.Internal && !IsTextOnly(second) && second.Text == snap.Text) snap = second;
        }
        Save(store, snap);
        return true;
    }

    private static void Save(ClipStore store, Snapshot snap)
    {
        var draft = ToDraft(snap);
        if (draft == null)
        {
            App.Log("剪切板内容不受支持或超出上限，已跳过");
            return;
        }
        if (IgnoredApps.Contains(ProcessName(snap.OwnerPid))) return;

        // 同一次复制常被分两次广播（先纯文本、随后补 HTML），补齐窗口在慢机上可能赶不上：
        // 这里再按「同文本 + 2.5 秒内」兜一次，只保留富的那条，避免记成两条
        if (draft.Text.Length > 0 && draft.Kind != "image" && draft.Text == _lastSavedText
            && (DateTime.UtcNow - _lastSavedAt).TotalSeconds < 2.5)
        {
            var newRich = draft.Kind == "rich";
            var oldRich = _lastSavedKind == "rich";
            if (!newRich || oldRich)
            {
                App.Log("同文本的重复广播：保留已记录的那条，跳过本次");
                if (newRich && oldRich && _lastSavedId > 0) store.Touch(_lastSavedId);
                return;
            }
            // 这次才是补齐的富文本：把刚存的纯文本那条换成富文本
            if (_lastSavedId > 0)
            {
                store.Delete(_lastSavedId);
                App.Log("同文本补齐为富文本，替换刚记录的纯文本那条");
            }
        }

        var (added, item) = store.Add(draft);
        var removed = store.EnforceLimits(MaxItems, MaxImages, MaxBytes);
        App.Log(added
            ? $"剪切板新增 {item.KindLabel}：{item.Summary}（{item.SizeText}，来源 {snap.Source}）"
            : $"剪切板已存在同样内容，提到最前：{item.Summary}");
        if (removed > 0) App.Log($"剪切板超出上限，淘汰 {removed} 条旧记录");
        _lastSavedId = item.Id;
        _lastSavedText = draft.Text;
        _lastSavedKind = item.Kind;
        _lastSavedAt = DateTime.UtcNow;
        ItemsChanged?.Invoke();
    }

    private static ClipDraft? ToDraft(Snapshot snap)
    {
        // 富文本（HTML 或 RTF）优先，其次图片，最后纯文本
        if (snap.Html.Length > 0 || snap.Rtf.Length > 0)
        {
            if (snap.Html.Length + snap.Rtf.Length > RichLimit) return null;
            var plain = snap.Text.Length > TextLimit ? snap.Text[..TextLimit] : snap.Text;
            if (plain.Length == 0 && snap.Html.Length > 0) plain = StripTags(snap.Html);
            return new ClipDraft { Kind = "rich", Text = plain, Html = snap.Html, Rtf = snap.Rtf, Source = snap.Source };
        }

        var png = snap.Png ?? TryConvertDib(snap.Dib);
        if (png != null)
        {
            var (bytes, w, h) = NormalizeImage(png);
            if (bytes == null || bytes.Length == 0 || bytes.Length > ImageLimit) return null;
            return new ClipDraft { Kind = "image", PngBytes = bytes, Width = w, Height = h, Source = snap.Source };
        }

        if (snap.Text.Length > 0)
        {
            var text = snap.Text.Length > TextLimit ? snap.Text[..TextLimit] : snap.Text;
            return new ClipDraft { Kind = "text", Text = text, Source = snap.Source };
        }
        return null;
    }

    /// <summary>从 CF_HTML 里粗略取一段纯文本兜底（拿不到 CF_UNICODETEXT 时）</summary>
    private static string StripTags(string html)
    {
        try
        {
            var start = html.IndexOf("<!--StartFragment-->", StringComparison.Ordinal);
            var body = start >= 0 ? html[(start + 20)..] : html;
            var end = body.IndexOf("<!--EndFragment-->", StringComparison.Ordinal);
            if (end > 0) body = body[..end];
            var sb = new StringBuilder(body.Length);
            var inTag = false;
            foreach (var ch in body)
            {
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>') { inTag = false; sb.Append(' '); continue; }
                if (!inTag) sb.Append(ch);
            }
            var text = System.Net.WebUtility.HtmlDecode(sb.ToString());
            text = string.Join('\n', text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
            return text.Length > TextLimit ? text[..TextLimit] : text;
        }
        catch { return ""; }
    }

    // ---------- 图片处理 ----------

    /// <summary>CF_DIB → PNG；超过 1600px 长边先等比缩小，控制在 5 MB 以内</summary>
    private static (byte[]? Bytes, int Width, int Height) NormalizeImage(byte[] pngOrDib)
    {
        try
        {
            using var src = new System.Drawing.Bitmap(new MemoryStream(pngOrDib));
            var w = src.Width;
            var h = src.Height;
            System.Drawing.Bitmap target = src;
            var scaled = false;
            var longSide = Math.Max(w, h);
            if (longSide > 1600)
            {
                var k = 1600.0 / longSide;
                target = new System.Drawing.Bitmap(src, (int)(w * k), (int)(h * k));
                scaled = true;
            }
            try
            {
                using var ms = new MemoryStream();
                target.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return (ms.ToArray(), target.Width, target.Height);
            }
            finally
            {
                if (scaled) target.Dispose();
            }
        }
        catch (Exception ex)
        {
            App.Log("剪切板图片转换失败: " + ex.Message);
            return (null, 0, 0);
        }
    }

    private static byte[]? TryConvertDib(byte[]? dib)
    {
        if (dib == null || dib.Length < 40) return null;
        try
        {
            var header = new byte[14];
            header[0] = (byte)'B';
            header[1] = (byte)'M';
            var size = 14 + dib.Length;
            BitConverter.GetBytes(size).CopyTo(header, 2);
            BitConverter.GetBytes(14 + 40).CopyTo(header, 10); // 假设无调色板偏移修正
            var bmp = new byte[14 + dib.Length];
            header.CopyTo(bmp, 0);
            dib.CopyTo(bmp, 14);
            using var ms = new MemoryStream(bmp);
            using var img = new System.Drawing.Bitmap(ms);
            using var outMs = new MemoryStream();
            img.Save(outMs, System.Drawing.Imaging.ImageFormat.Png);
            return outMs.ToArray();
        }
        catch (Exception ex)
        {
            App.Log("CF_DIB 转 PNG 失败，改用 WPF 读图: " + ex.Message);
            try
            {
                var source = Clipboard.GetImage();
                if (source == null) return null;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(source));
                using var ms = new MemoryStream();
                enc.Save(ms);
                return ms.ToArray();
            }
            catch { return null; }
        }
    }

    // ---------- 读取原始格式 ----------

    private sealed class Snapshot
    {
        public string Text = "";
        public string Html = "";
        public string Rtf = "";
        public byte[]? Png;
        public byte[]? Dib;
        public bool Internal;
        public string Source = "";
        public uint OwnerPid;
    }

    private const uint CF_UNICODETEXT = 13;
    private const uint CF_DIB = 8;

    private static uint _fmtHtml, _fmtRtf, _fmtPng, _fmtInternal;

    private static Snapshot? TryReadSnapshot()
    {
        if (!OpenClipboard(IntPtr.Zero)) return null;
        try
        {
            if (_fmtInternal == 0)
            {
                _fmtHtml = RegisterClipboardFormat("HTML Format");
                _fmtRtf = RegisterClipboardFormat("Rich Text Format");
                _fmtPng = RegisterClipboardFormat("PNG");
                _fmtInternal = RegisterClipboardFormat("ChatSnippet Internal");
            }

            var snap = new Snapshot();
            if (IsClipboardFormatAvailable(_fmtInternal)) snap.Internal = true;

            snap.Text = ReadText(CF_UNICODETEXT) ?? "";
            snap.Html = ReadUtf8(_fmtHtml) ?? "";
            snap.Rtf = ReadAnsi(_fmtRtf) ?? "";
            snap.Png = ReadBytes(_fmtPng);
            snap.Dib = ReadBytes(CF_DIB);

            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero) owner = GetForegroundWindow();
            GetWindowThreadProcessId(owner, out var pid);
            snap.OwnerPid = pid;
            snap.Source = ProcessName(pid);
            return snap;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static string ProcessName(uint pid)
    {
        if (pid == 0) return "";
        try { return System.Diagnostics.Process.GetProcessById((int)pid).ProcessName + ".exe"; }
        catch { return ""; }
    }

    private static byte[]? ReadBytes(uint format)
    {
        if (format == 0 || !IsClipboardFormatAvailable(format)) return null;
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = (long)GlobalSize(handle);
        if (size <= 0 || size > 64L * 1024 * 1024) return null;
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    private static string? ReadText(uint format)
    {
        var bytes = ReadBytes(format);
        if (bytes == null || bytes.Length < 2) return null;
        var text = Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        return text.Length == 0 ? null : text;
    }

    private static string? ReadUtf8(uint format)
    {
        var bytes = ReadBytes(format);
        if (bytes == null || bytes.Length == 0) return null;
        var text = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        return text.Length == 0 ? null : text;
    }

    private static string? ReadAnsi(uint format)
    {
        var bytes = ReadBytes(format);
        if (bytes == null || bytes.Length == 0) return null;
        var text = Encoding.Latin1.GetString(bytes).TrimEnd('\0');
        return text.Length == 0 ? null : text;
    }

    // ---------- P/Invoke ----------

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr hMem);
}

