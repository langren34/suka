using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace ChatSnippet.Services;

/// <summary>
/// 图片文字识别后台队列：卡片保存后排队识别，识别结果写入 cards.ocr_text。
/// 串行执行、单线程识别，不在搜索时临时识别图片。
/// </summary>
public static class OcrQueue
{
    /// <summary>「自动识别图片文字」开关（设置-通用-搜索）</summary>
    public static bool Enabled { get; set; } = true;

    public static CardStore? Store { get; set; }

    /// <summary>识别完成、文本已写入数据库（在后台线程触发）</summary>
    public static event Action? CardsUpdated;

    private static readonly ConcurrentQueue<(long Id, string Key)> Items = new();
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Signal = new(0);
    private static Task? _worker;
    private static int _done;

    public static int DoneCount => Volatile.Read(ref _done);

    public static void Start(CardStore store)
    {
        Store = store;
        _worker ??= Task.Run(LoopAsync);
    }

    public static void Stop() => Enabled = false;

    /// <summary>卡片保存后调用：图片有变化且开关打开时排队</summary>
    public static void OnCardSaved(Card card)
    {
        if (!Enabled || Store == null || !OcrService.Available) return;
        if (card.Id <= 0) return;
        var key = ImageKey(card);
        if (key == null) return;                 // 没有图片
        if (string.Equals(card.OcrKey, key, StringComparison.Ordinal)) return; // 同一批图片已识别过
        Push(card.Id, key);
    }

    /// <summary>启动时补扫：有图片但从没识别过的卡片</summary>
    public static void ScanMissing()
    {
        if (!Enabled || Store == null || !OcrService.Available) return;
        foreach (var card in Store.Cards.ToList())
        {
            var key = ImageKey(card);
            if (key == null) continue;
            if (string.Equals(card.OcrKey, key, StringComparison.Ordinal)) continue;
            Push(card.Id, key);
        }
    }

    /// <summary>模型切换后清掉去重记录，让同一张卡在新模型下重新识别一次</summary>
    public static void ResetKnown() => Known.Clear();

    private static void Push(long id, string key)
    {
        var token = id + "|" + key;
        if (!Known.Add(token)) return;
        Items.Enqueue((id, key));
        Signal.Release();
    }

    /// <summary>图片指纹：图片块 + 富文本内嵌图片，任一处变化都会重新识别</summary>
    private static string? ImageKey(Card card)
    {
        var srcs = card.Blocks
            .Where(b => b.Type == "img" && !string.IsNullOrWhiteSpace(b.Src))
            .Select(b => b.Src!.Trim())
            .ToList();
        if (srcs.Count == 0 && string.IsNullOrWhiteSpace(card.RichXaml)) return null;
        // 引擎与模型代号进指纹：换引擎或换模型（mobile ↔ server）后旧结果自动失效、整库重扫一次
        var raw = OcrModels.ActiveKey + "\u0003" + string.Join("\u0001", srcs) + "\u0002" + (card.RichXaml ?? "");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16];
    }

    private static async Task LoopAsync()
    {
        while (true)
        {
            await Signal.WaitAsync().ConfigureAwait(false);
            while (Items.TryDequeue(out var item))
            {
                try { await ProcessAsync(item.Id, item.Key).ConfigureAwait(false); }
                catch (Exception ex) { App.Log("OCR 队列异常: " + ex.Message); }
            }

            // 一批识别跑完就把大对象（图像缓冲、推理张量）收掉，避免常驻内存一直挂着
            GC.Collect(2, GCCollectionMode.Optimized, false, false);
        }
    }

    private static async Task ProcessAsync(long id, string key)
    {
        var store = Store;
        if (store == null) return;
        var card = store.Cards.FirstOrDefault(c => c.Id == id);
        if (card == null) return;

        var srcs = card.Blocks
            .Where(b => b.Type == "img" && !string.IsNullOrWhiteSpace(b.Src))
            .Select(b => b.Src!.Trim())
            .ToList();

        var texts = new List<string>();
        foreach (var src in srcs)
        {
            var bytes = OcrService.TryReadImageBytes(src);
            if (bytes == null) continue;
            var text = await OcrService.RecognizeStableAsync(bytes).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text)) texts.Add(text);
        }

        // 富文本卡：截图通常内嵌在 XamlPackage 里
        foreach (var bytes in OcrService.TryReadRichImages(card.RichXaml))
        {
            var text = await OcrService.RecognizeStableAsync(bytes).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text)) texts.Add(text);
        }

        // 按行去重合并（注意不能对字符串直接 Distinct，那会按字符去重）
        var merged = texts
            .SelectMany(t => t.Split('\n'))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var ocr = string.Join("\n", merged).Trim();
        if (ocr.Length > 4000) ocr = ocr[..4000];

        store.SetOcrText(id, ocr, key);
        card.OcrText = ocr;
        card.OcrKey = key;
        Interlocked.Increment(ref _done);
        App.Log($"OCR 完成：卡片 {id}，{ocr.Length} 字");
        CardsUpdated?.Invoke();
    }
}
